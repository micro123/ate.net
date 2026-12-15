using System.Text.Json;
using System.Text.Json.Serialization;
using Jint;
using Jint.Native;
using SimpleSharp.TestEngine;

namespace Ate.Scripts;

// Each module gets a separate interpreter for one run. Only primitives cross the boundary.
internal sealed class JsModule : IDisposable
{
    private readonly Engine _engine;
    private readonly string _file;

    public JsModule(string file, string source, string entry, CancellationToken token)
    {
        _file = file;
        _engine = new Engine(options =>
        {
            options.Strict().LimitRecursion(48).MaxStatements(25000).LimitMemory(8_000_000)
                .TimeoutInterval(TimeSpan.FromSeconds(1)).CancellationToken(token);
            options.Constraints.MaxArraySize = 65536;
            options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(100);
            options.Host.StringCompilationAllowed = false;
        });
        try
        {
            _engine.Execute(source, file);
            if (!_engine.Evaluate($"typeof {entry} === 'function'").AsBoolean())
                throw new InvalidDataException($"缺少函数 {entry}。");
        }
        catch (Exception error)
        {
            Dispose();
            token.ThrowIfCancellationRequested();
            throw Fault(error);
        }
    }

    private InvalidDataException Fault(Exception error)
    {
        string info = error.Message;
        if (error is Jint.Runtime.JavaScriptException js) info += " " + js.JavaScriptStackTrace;
        return new InvalidDataException($"{_file}  {info[..Math.Min(info.Length, 768)]}", error);
    }

    public JsValue Call(string method, params object[] args)
    {
        try { return _engine.Invoke(method, args); }
        catch (Exception error) { throw Fault(error); }
    }

    public double Number(string method, params object[] args)
    {
        var result = Call(method, args);
        if (!result.IsNumber() || !double.IsFinite(result.AsNumber()))
            throw new TestStepException("ScriptValue", $"{_file}  {method} 必须返回有限数值。");
        return result.AsNumber();
    }

    public void Dispose() => _engine.Dispose();
}

internal sealed class ScriptDevice(ScriptProject project, string station, CancellationToken runToken) : ITestDeviceProvider
{
    public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<ITestDeviceSession>(new Session(new("driver.js", project.Driver, "exchange", runToken), station));
    }

    private sealed class Session(JsModule driver, string station) : ITestDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new("SIMULATED:js-" + station, "JS virtual bench",
            new HashSet<string> { "exchange" }, Simulation: true);
        public Task<bool> VerifySafeStateAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operation != "exchange") throw new TestStepException("ScriptOperation", "不支持此操作。");
            double raw = driver.Number("exchange", inputs["command"].Text!, inputs["argument"].Number, station);
            return Task.FromResult<IReadOnlyDictionary<string, TestValue>>(
                new Dictionary<string, TestValue> { ["raw"] = TestValue.Numeric(raw) });
        }

        public ValueTask DisposeAsync()
        {
            driver.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed record ScriptRequest(string Label, string Command, double Argument, string Item, string Unit, double Low, double High);

internal sealed class ScriptSequence : IDisposable
{
    private const int StepLimit = 64;
    private const string Bridge = """

        function test(Label, Command, Argument, Item, Unit, Low, High) {
            return { Label, Command, Argument, Item, Unit, Low, High };
        }
        let sequence;
        function begin(station, serial) {
            sequence = flow(station, serial);
            if (!sequence || typeof sequence.next !== "function")
                throw new Error("flow must be a generator function");
            return advance();
        }
        function advance(value, pass, raw) {
            const r = sequence.next({ value, pass, raw });
            if (typeof r.done !== "boolean") throw new Error("Expected synchronous flow");
            if (r.done) return "";
            if (!r.value || typeof r.value !== "object") throw new Error("Expected yield test(...)");
            return JSON.stringify(r.value);
        }
        """;

    private static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };
    private readonly JsModule _flow, _items;
    private ScriptRequest? _next;
    private Exception? _pendingError;
    private int _count;

    public ScriptSequence(ScriptProject project, string station, string serial, CancellationToken token)
    {
        _flow = new("flow.js", project.Flow + Bridge, "flow", token);
        try
        {
            _items = new("items.js", project.Items, "evaluate", token);
            try
            {
                _next = Request(_flow.Call("begin", station, serial)) ?? throw new InvalidDataException("flow.js 没有测试项。");
            }
            catch { _items.Dispose(); throw; }
        }
        catch { _flow.Dispose(); throw; }
    }

    private static ScriptRequest? Request(JsValue result)
    {
        if (!result.IsString() || result.AsString().Length > 2048) throw new InvalidDataException("flow.js 步骤格式错误。");
        if (result.AsString() == "") return null;
        ScriptRequest? request;
        try { request = JsonSerializer.Deserialize<ScriptRequest>(result.AsString(), Json); }
        catch (JsonException e) { throw new InvalidDataException("flow.js 测试项字段无效。 " + e.Message, e); }
        static bool Valid(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 64 && !name.Any(char.IsControl);
        if (request == null || !Valid(request.Label) || !Valid(request.Command) || !Valid(request.Item) ||
            !Valid(request.Unit) || !double.IsFinite(request.Low) || !double.IsFinite(request.High) ||
            !double.IsFinite(request.Argument) || request.Low > request.High)
            throw new InvalidDataException("flow.js 项目名称、操作、数值、单位或限值无效。");
        return request;
    }

    public static CompiledTestPlan Prepare(TestRegistry registry, string digest, IReadOnlyDictionary<string, ScriptSequence> sequences,
        string name = "draft", int version = 1)
    {
        registry.Register(new TestStepRegistration("ate.js", 1, [],
            [new("label", TestValueKind.Text), new("command", TestValueKind.Text), new("argument", TestValueKind.Number),
             new("item", TestValueKind.Text), new("raw", TestValueKind.Number), new("value", TestValueKind.Number),
             new("unit", TestValueKind.Text), new("low", TestValueKind.Number), new("high", TestValueKind.Number),
             new("done", TestValueKind.Boolean)], () => new Step(sequences),
            RequiredDeviceCapabilities: new Dictionary<string, string> { ["bench"] = "exchange" }));
        return registry.Compile(new()
        {
            Id = "script-bench", Version = version, Title = "JavaScript / " + name, RunTimeout = TimeSpan.FromSeconds(30),
            Inputs = [new("sourceHash", TestValueKind.Text, Default: TestValue.String(digest)),
                new("project", TestValueKind.Text, Default: TestValue.String(name))],
            Main = new()
            {
                Id = "main", Kind = TestNodeKind.Repeat, Iterations = StepLimit + 1,
                Children = [new() { Id = "test", TypeId = "ate.js", Timeout = TimeSpan.FromSeconds(5) }],
                Exports = new Dictionary<string, TestExport> { ["done"] = new("test", "done", TestReduction.Last) },
                Until = new(TestPredicateKind.Equal, "done", TestValue.Bool(true)),
                UntilExhausted = TestVerdict.Indeterminate
            }
        });
    }

    private sealed class Step(IReadOnlyDictionary<string, ScriptSequence> sequences) : ITestStep
    {
        public Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token) =>
            sequences[context.Invocation.StationId].ExecuteAsync(context, token);
    }

    private async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_pendingError != null) throw new TestStepException("Flow", _pendingError.Message);
        if (++_count > StepLimit) throw new TestStepException("StepLimit", $"flow.js 超过 {StepLimit} 项上限。");
        var request = _next ?? throw new InvalidDataException("流程已结束。");
        var values = new Dictionary<string, TestValue>
        {
            ["command"] = TestValue.String(request.Command), ["argument"] = TestValue.Numeric(request.Argument)
        };
        var response = await context.DeviceAsync("bench", "exchange", values, token);
        double raw = response["raw"].Number;
        double value = _items.Number("evaluate", request.Item, raw, request.Argument);
        bool pass = value >= request.Low && value <= request.High;
        // A broken next yield must not erase the measurement we just took.
        try { _next = Request(_flow.Call("advance", value, pass, raw)); }
        catch (InvalidDataException error) { _pendingError = error; }
        token.ThrowIfCancellationRequested();
        values["label"] = TestValue.String(request.Label);
        values["item"] = TestValue.String(request.Item);
        values["raw"] = TestValue.Numeric(raw);
        values["value"] = TestValue.Numeric(value);
        values["unit"] = TestValue.String(request.Unit);
        values["low"] = TestValue.Numeric(request.Low);
        values["high"] = TestValue.Numeric(request.High);
        values["done"] = TestValue.Bool(_next == null && _pendingError == null);
        return new(values, pass ? TestVerdict.Pass : TestVerdict.Fail);
    }

    public void Dispose() { _items.Dispose(); _flow.Dispose(); }
}
