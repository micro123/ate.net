using Jint;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Ate.Scripts;

internal sealed record WorkerInput(string Action, ScriptProject? Project = null, string? Station = null,
    string? Serial = null, DebugPlan? Debug = null, ScriptRequest? Request = null, double Value = 0,
    bool Pass = false, double Raw = 0, string? Expression = null, int? StationIndex = null, Route[]? Routes = null,
    string? Method = null, string? Payload = null, Guid Operation = default,
    IReadOnlyDictionary<string, string[]>? Services = null);
internal sealed record WorkerReply(string? Next = null, double Value = 0, double[]? Samples = null,
    double Period = 0, string? Error = null, ScriptPause? Pause = null, string? Clock = null, int FirstSample = 0,
    string? Payload = null, Guid Operation = default, ServiceCall? Service = null);

// One child process owns all JS state for one simulated station run. Only the parent owns TestEngine.
internal sealed class ScriptWorker : IDisposable
{
    private readonly Process _process;
    private readonly DebugPoint? _debug;
    private readonly CancellationToken _token;
    public bool Debugging => _debug != null;
    public int ProcessId => _process.Id;
    internal static ScriptWorker OpenDevice(ScriptProject project, CancellationToken token,
        IReadOnlyDictionary<string, string[]>? services = null, DebugPoint? debug = null) =>
        new(new WorkerInput("device", project, Services: services, Debug: debug?.Plan), token, debug);
    public ScriptWorker(ScriptProject project, string station, string serial, CancellationToken token, DebugPoint? debug, bool manual = false,
        int? stationIndex = null, Route[]? routes = null)
        : this(new WorkerInput(manual ? "manual" : "init", project, station, serial, debug?.Plan, StationIndex: stationIndex, Routes: routes), token, debug) { }

    internal static double Calculate(string expression, double input, CancellationToken token)
    {
        using var worker = new ScriptWorker(new WorkerInput("scalar", Value: input, Expression: expression), token, null);
        return worker.First.Value;
    }

    internal static string Executable()
    {
        var name = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name switch
        {
            "Ate.Runner" => "Ate.Runner",
            "Ate.Runner.Headless" => "Ate.Runner.Headless",
            "Ate.Studio" or "Ate.Checks" => "Ate.Studio",
            _ => throw new InvalidOperationException("未知脚本宿主。")
        };
        var file = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? name + ".exe" : name);
        if (!File.Exists(file) || !OperatingSystem.IsWindows() && (File.GetUnixFileMode(file) &
            (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            throw new InvalidOperationException("缺少可执行的脚本子进程入口。");
        return file;
    }

    private ScriptWorker(WorkerInput init, CancellationToken token, DebugPoint? debug)
    {
        token.ThrowIfCancellationRequested();
        _debug = debug;
        // The connect token belongs to the handshake only. Each later device call has its own deadline.
        _token = init.Action == "device" ? default : token;
        _process = Process.Start(new ProcessStartInfo(Executable())
        {
            ArgumentList = { "--script-worker" }, UseShellExecute = false, CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            RedirectStandardInput = true, RedirectStandardOutput = true
        }) ?? throw new IOException("无法启动脚本进程。");
        try { First = Ask(init, token); }
        catch { Dispose(); throw; }
    }
    public WorkerReply First { get; }

    internal static string ReadDeviceFrame(TextReader reader)
    {
        var frame = new StringBuilder();
        while (frame.Length < 524288)
        {
            int ch = reader.Read();
            if (ch < 0) throw new EndOfStreamException("脚本进程意外退出。");
            if (ch == '\n') return frame.ToString();
            frame.Append((char)ch);
        }
        throw new InvalidDataException("设备通信帧超限。");
    }

    public WorkerReply Ask(WorkerInput input, CancellationToken token, ScriptServiceInvocation? invocation = null)
    {
        bool device = input.Action is "device" or "invoke";
        var remaining = TimeSpan.FromSeconds(8);
        var activeSince = Stopwatch.GetTimestamp();
        using var deadline = device ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
        if (deadline != null)
        {
            deadline.CancelAfter(remaining);
            token = deadline.Token;
        }
        using var registration = token.Register(Terminate);
        using var runRegistration = _token.Register(Terminate);
        try
        {
            token.ThrowIfCancellationRequested();
            _process.StandardInput.WriteLine(JsonSerializer.Serialize(input));
            while (true)
            {
                string? line = device ? ReadDeviceFrame(_process.StandardOutput) :
                    _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8), token).GetAwaiter().GetResult();
                token.ThrowIfCancellationRequested();
                if (line == null) throw new IOException("脚本进程意外退出。");
                var reply = JsonSerializer.Deserialize<WorkerReply>(line) ?? throw new IOException("脚本进程响应无效。");
                if (reply.Error != null) throw new InvalidDataException(reply.Error);
                if (reply.Operation != input.Operation) throw new InvalidDataException("设备调用标识不匹配。");
                if (reply.Service != null)
                {
                    if (invocation == null || reply.Payload != null || reply.Pause != null || input.Action != "invoke")
                        throw new InvalidDataException("当前调用不允许服务请求。");
                    var response = invocation.DispatchAsync(reply.Service, token).GetAwaiter().GetResult();
                    _process.StandardInput.WriteLine(JsonSerializer.Serialize(response));
                    continue;
                }
                if (reply.Pause == null) return reply;
                if (_debug == null) throw new IOException("未请求断点。");
                if (deadline != null)
                {
                    // Exclude human pauses only. Time spent running JS and servicing requests stays bounded.
                    deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                    remaining -= Stopwatch.GetElapsedTime(activeSince);
                    if (remaining <= TimeSpan.Zero) throw new TimeoutException("驱动调试执行超时。");
                }
                var step = _debug.OnPause(reply.Pause, token).WaitAsync(TimeSpan.FromMinutes(3), token).GetAwaiter().GetResult();
                activeSince = Stopwatch.GetTimestamp();
                deadline?.CancelAfter(remaining);
                _process.StandardInput.WriteLine(step.ToString());
            }
        }
        catch (Exception ex)
        {
            Terminate();
            token.ThrowIfCancellationRequested();
            _token.ThrowIfCancellationRequested();
            throw new InvalidDataException("脚本进程  " + ex.Message, ex);
        }
    }

    private void Terminate()
    {
        try { if (!_process.HasExited) _process.Kill(); }
        catch (InvalidOperationException) { }
    }
    public void Dispose()
    {
        try
        {
            try { _process.StandardInput.Close(); }
            catch (IOException) { Terminate(); }
            if (!_process.WaitForExit(500)) { Terminate(); _process.WaitForExit(); }
        }
        finally { _process.Dispose(); }
    }

    public static int Serve()
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            var init = JsonSerializer.Deserialize<WorkerInput>(Console.ReadLine()!)!;
            if (init.Action == "device")
            {
                var services = init.Services == null ? null : new ScriptServiceClient(init.Services);
                var debugger = init.Debug == null ? null : new ScriptDebugger(init.Project!, init.Debug, driverOnly:true);
                using var module = new JsModule("driver.js", init.Project!.Driver, "invokeDevice", debugger,
                    new ModuleGraph(init.Project), null, services);
                Send(new());
                while (Console.ReadLine() is { } message)
                {
                    var request = JsonSerializer.Deserialize<WorkerInput>(message)!;
                    if (request.Action != "invoke" || request.Method == null || request.Payload == null)
                        throw new InvalidDataException("无效的设备方法请求。");
                    services?.Begin(request.Operation);
                    if (debugger != null) debugger.Operation = request.Operation;
                    var result = module.Call("invokeDevice", request.Method, request.Payload);
                    if (!result.IsString() || result.AsString().Length > 262144)
                        throw new InvalidDataException("设备方法返回值无效或过大。");
                    Send(new(Payload: result.AsString(), Operation: request.Operation));
                }
                return 0;
            }
            if (init.Action == "scalar")
            {
                using var engine = new Engine(o =>
                {
                    o.Strict().LimitRecursion(48).MaxStatements(25000).LimitMemory(8_000_000).TimeoutInterval(TimeSpan.FromSeconds(1));
                    o.Constraints.MaxArraySize = 65536;
                    o.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(100);
                    o.Host.StringCompilationAllowed = false;
                });
                engine.SetValue("input", init.Value);
                var value = engine.Evaluate("(" + init.Expression + ")");
                if (!value.IsNumber() || !double.IsFinite(value.AsNumber()))
                    throw new InvalidDataException("JS 表达式必须返回有限数值");
                Send(new(Value: value.AsNumber()));
                return 0;
            }
            using var runtime = new ScriptRuntime(init);
            Send(init.Action == "manual" ? new() : new(Next: runtime.Begin(init.Station!, init.Serial!)));
            while (Console.ReadLine() is { } line)
            {
                var command = JsonSerializer.Deserialize<WorkerInput>(line)!;
                Send(command.Action switch
                {
                    "exchange" => runtime.Exchange(command.Request!),
                    "read" when init.Action == "manual" => runtime.Exchange(command.Request!, includeSamples: true),
                    "evaluate" => runtime.Evaluate(command.Request!, command.Raw),
                    "advance" => new(Next: runtime.Advance(command.Value, command.Pass, command.Raw)),
                    _ => throw new InvalidDataException("未知脚本请求。")
                });
            }
            return 0;
        }
        catch (Exception error)
        {
            Send(new(Error: error.Message[..Math.Min(1500, error.Message.Length)]));
            return 1;
        }
    }

    private static void Send(WorkerReply response) => Console.WriteLine(JsonSerializer.Serialize(response));

    internal static DebugAction Pause(ScriptPause pause, Guid operation = default)
    {
        Send(new(Pause: pause, Operation: operation));
        if (Enum.TryParse<DebugAction>(Console.ReadLine(), out var action) && Enum.IsDefined(action)) return action;
        throw new IOException("调试已断开。");
    }
}
