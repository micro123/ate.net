using Jint;
using Jint.Native;
using Jint.Runtime.Debugger;
using System.Text.Json;
using SimpleSharp.TestEngine;

namespace Ate.Scripts;

// Each module gets a separate interpreter for one run. Only primitives cross the boundary.
internal sealed class JsModule : IDisposable
{
    private readonly Engine _engine;
    private readonly string _file;

    public JsModule(string file, string source, string entry, ScriptDebugger? debugger, ModuleGraph modules, string? sdk,
        ScriptServiceClient? services = null)
    {
        _file = file;
        _engine = new Engine(options =>
        {
            options.Strict().LimitRecursion(48).MaxStatements(25000).LimitMemory(8_000_000);
            if (debugger == null) options.TimeoutInterval(TimeSpan.FromSeconds(services == null ? 1 : 8));
            else options.DebugMode().InitialStepMode(StepMode.Into);
            options.Constraints.MaxArraySize = 65536;
            options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(100);
            options.Host.StringCompilationAllowed = false;
        });
        try
        {
            if (debugger != null) _engine.Debugger.Step += (_, info) => debugger.Visit(_engine, info);
            if (sdk != null) ScriptSdk.Install(_engine, file, sdk);
            services?.Install(_engine);
            modules.Install(_engine, file);
            _engine.Execute(source, file);
            if (entry != "" && !_engine.Evaluate($"typeof {entry} === 'function'").AsBoolean())
                throw new InvalidDataException($"缺少函数 {entry}。");
        }
        catch (Exception error)
        {
            Dispose();
            throw Fault(error);
        }
    }

    private InvalidDataException Fault(Exception error)
    {
        if (error is Acornima.ParseErrorException syntax)
            return new InvalidDataException($"{_file}:{syntax.LineNumber}:{syntax.Column}  {syntax.Message}", error);
        string info = error.Message;
        if (error is Jint.Runtime.JavaScriptException js) info += " " + js.JavaScriptStackTrace;
        return new InvalidDataException($"{_file}  {info[..Math.Min(info.Length, 768)]}", error);
    }

    public JsValue Call(string method, params object[] args)
    {
        try
        {
            var result = _engine.Invoke(method, args);
            _engine.Advanced.ProcessTasks();
            return result.UnwrapIfPromise(TimeSpan.FromSeconds(1));
        }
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

internal sealed class ScriptRuntime : IDisposable
{
    private const string Bridge = """

        function test(Label, Command, Argument, Item, Unit, Low, High) {
            return { Label, Command, Argument, Item, Unit, Low, High };
        }
        function* recipe(group) {
            for (const [index, step] of lab.Sequence.entries()) {
                if (!step.Enabled || (group !== undefined && group !== step.Group && !step.Group.startsWith(group + "/"))) continue;
                const spec = lab.Library.find(x => x.Name === step.Item);
                const request = test(spec.Name, spec.Role + "." + spec.Command, step.Argument,
                    spec.Method, spec.Unit, step.Low, step.High);
                request.RecipeNumber = index + 1;
                yield request;
            }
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

    private readonly JsModule _flow, _items, _driver;
    private readonly ScriptDebugger? _debugger;
    private readonly string _station;
    private readonly LabPlan? _lab;
    private readonly Route? _bench;
    private readonly SignalModel? _signals;
    private double[]? _samples;
    private double _period;
    private string? _clock;
    private int _firstSample;
    private bool _async;

    public ScriptRuntime(WorkerInput init)
    {
        var project = init.Project!;
        _station = init.Station!;
        var modules = new ModuleGraph(project);
        var debugger = _debugger = init.Debug == null ? null : new ScriptDebugger(project, init.Debug);
        _lab = project.DevicePlan();
        if (_lab == null) _bench = init.Routes?.Single();
        else if (init.Routes != null) _lab = _lab with { Routes = init.Routes };
        if (_lab?.Network != null) _signals = new(_lab.Network, _lab.Routes, _station);
        var frame = _lab?.SdkVersion != null || _lab?.Variables != null || _lab?.Sequence.Any(x => x.Bindings != null) == true
            ? new VariableFrame(_lab!, _station, init.Serial!, init.StationIndex) : null;
        string? sdk = _lab?.SdkVersion == null ? null : ScriptSdk.Configuration(init, frame!);
        string config = JsonSerializer.Serialize(frame?.Resolved ?? _lab);
        string variables = frame == null ? "" : "\nconst vars = Object.freeze(" + JsonSerializer.Serialize(frame.At("station")) + ");";

        try
        {
            _driver = new("driver.js", project.Driver + variables + """

                function hasDriver(name) { return Object.hasOwn(globalThis, name) && typeof globalThis[name] === "function"; }
                function readDriver(method, cmd, arg, station, json) {
                    const route = JSON.parse(json);
                    const fn = globalThis[method];
                    if (typeof fn !== "function") throw new Error("Missing driver " + method);
                    const data = fn(cmd, arg, station, route, dut);
                    return data && typeof data.then === "function" ? data.then(encodeReading) : encodeReading(data);
                }
                function encodeReading(data) {
                    const reply = typeof data === "number" ? {value:data} : data;
                    if (!reply || !Number.isFinite(reply.value)) throw new Error("Invalid virtual reading");
                    if (reply.samples !== undefined && (!Array.isArray(reply.samples) ||
                        reply.samples.length > 1024 || reply.samples.length < 2 ||
                        !reply.samples.every(Number.isFinite) || !Number.isFinite(reply.period) || reply.period <= 0))
                        throw new Error("Invalid waveform");
                    return JSON.stringify(reply);
                }
                """ + $"\nconst dut = {{nominal:{JsonSerializer.Serialize(_lab?.Nominal)}, resistance:{JsonSerializer.Serialize(_lab?.Resistance)}, current:0, seated:{JsonSerializer.Serialize(_lab?.UnseatedStation != _station)}, fault:{JsonSerializer.Serialize(_lab?.FaultStation == _station)}}};",
                _lab == null ? "exchange" : "", debugger, modules, sdk);
            foreach (var route in _lab?.Routes ?? [])
                if (!_driver.Call("hasDriver", route.Driver).AsBoolean())
                    throw new InvalidDataException("driver.js 未找到驱动函数 " + route.Driver);
            _items = new("items.js", project.Items + variables + "\nfunction convert(i,v,a,s){return evaluate(i,v,a,JSON.parse(s));}",
                _lab?.SdkVersion == null ? "evaluate" : "__ateCalculate", debugger, modules, sdk);
            _flow = new("flow.js", project.Flow + variables + Bridge + "\nconst lab = " + config + ";", "flow", debugger, modules, sdk);
        }
        catch
        {
            _driver?.Dispose();
            _items?.Dispose();
            _flow?.Dispose();
            throw;
        }
    }

    public string Begin(string station, string serial)
    {
        if (_lab?.SdkVersion == null) return _flow.Call("begin", station, serial).AsString();
        _async = _flow.Call("__ateStart", station, serial).AsBoolean();
        return _flow.Call(_async ? "__ateTake" : "advance").AsString();
    }

    public string Advance(double value, bool pass, double raw)
    {
        if (!_async)
        {
            _debugger?.ResumeGenerator();
            return _flow.Call("advance", value, pass, raw).AsString();
        }
        _flow.Call("__ateComplete", value, pass, raw, JsonSerializer.Serialize(_samples), _period, _clock ?? "", _firstSample);
        return _flow.Call("__ateTake").AsString();
    }

    public WorkerReply Exchange(ScriptRequest request, bool includeSamples = false)
    {
        var parts = request.Command.Split('.', 2);
        var route = _lab?.Routes.Single(r => r.Role == parts[0]);
        var effective = _bench == null ? route : _bench with { Unit = request.Unit };
        var json = _driver.Call("readDriver", route?.Driver ?? "exchange", route == null ? request.Command : parts[1],
            request.Argument, _station, JsonSerializer.Serialize(effective)).AsString();
        if (json.Length > 65536) throw new InvalidDataException("driver.js 波形过长。");
        using var response = JsonDocument.Parse(json);
        var root = response.RootElement;
        _samples = root.TryGetProperty("samples", out var samples) ? samples.Deserialize<double[]>() : null;
        _period = _samples != null ? root.GetProperty("period").GetDouble() : 0;
        _clock = root.TryGetProperty("clock", out var clock) ? clock.GetString() : null;
        _firstSample = root.TryGetProperty("firstSample", out var first) ? first.GetInt32() : 0;
        if (_clock != null && (_samples == null || !LabPlan.Name(_clock)) ||
            _firstSample < 0 || _firstSample > 0 && _clock == null)
            throw new InvalidDataException("driver.js 采样时钟或起点无效。");
        double raw = root.GetProperty("value").GetDouble();
        if (_signals != null) raw = _signals.Exchange(parts[0], raw, _samples);
        return new(Value: raw, Samples: includeSamples ? _samples : null, Period: _period, Clock: _clock, FirstSample: _firstSample);
    }
    public WorkerReply Evaluate(ScriptRequest request, double raw) =>
        new(Value: _items.Number(_lab?.SdkVersion == null ? "convert" : "__ateCalculate",
                request.Item, raw, request.Argument, JsonSerializer.Serialize(_samples), _period, _clock ?? "", _firstSample),
            Samples: _samples, Period: _period, Clock: _clock, FirstSample: _firstSample);

    public void Dispose() { _driver.Dispose(); _flow.Dispose(); _items.Dispose(); }
}
