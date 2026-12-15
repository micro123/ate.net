using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Jint;
using Jint.Runtime.Debugger;

namespace Ate.Scripts;

public sealed record ScriptPause(string File, int Line, string Variables, string Stack);
public sealed record DebugPoint(string File, int Line, Func<ScriptPause, CancellationToken, Task<bool>> OnPause);
internal sealed record WorkerInput(string Action, ScriptProject? Project = null, string? Station = null,
    string? Serial = null, string? File = null, int Line = 0, ScriptRequest? Request = null, double Value = 0,
    bool Pass = false, double Raw = 0);
internal sealed record WorkerReply(string? Next = null, double Value = 0, double[]? Samples = null,
    double Period = 0, string? Error = null, ScriptPause? Pause = null);

// One child process owns all JS state for one simulated station run. Only the parent owns TestEngine.
internal sealed class ScriptWorker : IDisposable
{
    private readonly Process _process;
    private readonly DebugPoint? _debug;
    private readonly CancellationToken _token;
    public bool Debugging => _debug != null;
    public int ProcessId => _process.Id;
    public ScriptWorker(ScriptProject project, string station, string serial, CancellationToken token, DebugPoint? debug, bool manual = false)
    {
        token.ThrowIfCancellationRequested();
        _debug = debug;
        _token = token;
        // The installed executable hosts its own workers. Checks exercise the Studio application host.
        string host = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name switch
        {
            "Ate.Runner" => "Ate.Runner.exe",
            "Ate.Studio" or "Ate.Checks" => "Ate.Studio.exe",
            _ => throw new InvalidOperationException("未知脚本宿主。")
        };
        var path = Path.Combine(AppContext.BaseDirectory, host);
        _process = Process.Start(new ProcessStartInfo(path)
        {
            ArgumentList = { "--script-worker" }, UseShellExecute = false, CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            RedirectStandardInput = true, RedirectStandardOutput = true
        }) ?? throw new IOException("无法启动脚本进程。");
        try { First = Ask(new(manual ? "manual" : "init", project, station, serial, debug?.File, debug?.Line ?? 0), token); }
        catch { Dispose(); throw; }
    }
    public WorkerReply First { get; }

    public WorkerReply Ask(WorkerInput input, CancellationToken token)
    {
        using var registration = token.Register(Terminate);
        using var runRegistration = _token.Register(Terminate);
        try
        {
            _process.StandardInput.WriteLine(JsonSerializer.Serialize(input));
            while (true)
            {
                string? line = _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8), token).GetAwaiter().GetResult();
                if (line == null) throw new IOException("脚本进程意外退出。");
                var reply = JsonSerializer.Deserialize<WorkerReply>(line) ?? throw new IOException("脚本进程响应无效。");
                if (reply.Error != null) throw new InvalidDataException(reply.Error);
                if (reply.Pause == null) return reply;
                if (_debug == null) throw new IOException("未请求断点。");
                bool step = _debug.OnPause(reply.Pause, token).WaitAsync(TimeSpan.FromMinutes(3), token).GetAwaiter().GetResult();
                _process.StandardInput.WriteLine(step ? "step" : "resume");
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
            catch (IOException) when (_process.HasExited) { }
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

    internal static bool Pause(DebugInformation info, string file, int line)
    {
        var variables = new List<string>();
        foreach (var scope in info.CurrentScopeChain.Where(s => s.ScopeType != DebugScopeType.Global))
        foreach (var name in scope.BindingNames.Take(24))
        {
            try
            {
                var v = scope.GetBindingValue(name);
                if (v == null || v.IsObject()) continue;
                var text = v.ToString();
                variables.Add($"{name} = {text[..Math.Min(text.Length, 120)]}");
            }
            catch (Exception) { /* Uninitialized lexical bindings are not readable. */ }
        }
        string stack = string.Join(" → ", info.CallStack.Take(12).Select(f => f.FunctionName));
        Send(new(Pause: new(file, line, string.Join("\n", variables), stack)));
        return Console.ReadLine() switch { "step" => true, "resume" => false, _ => throw new IOException("调试已断开。") };
    }
}
