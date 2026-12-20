using System.Diagnostics;
using System.Text;
using System.Text.Json;

internal sealed record StationReply(string Id, string Serial, string State, bool Running, bool Finished,
    bool ReceiptPending, bool NeedsCheck, int Confirmed, string? LastDirectory);

internal sealed record RunnerReply(bool Ok, string? Error, bool Loaded, bool Running, bool Finished, bool ReceiptPending,
    bool NeedsCheck, string Prompt, string Title, string Status, string? LastDirectory, string Order, string Layout,
    string Prefix, bool Unique, string? Digest, string[] Serials, string[] States)
{
    public string[] StationIds { get; init; } = [];
    public string[] ScanOrder { get; init; } = [];
    public StationReply[] Stations { get; init; } = [];
    public bool AnyRunning { get; init; }
    public bool AnyReceipt { get; init; }
    public string? Station { get; init; }
    public string? PackageId { get; init; }
    public string? StationProfileHash { get; init; }
    public string? Mode { get; init; }
    public int? MaxParallel { get; init; }
}

// Exercise the installed executable, including its own child processes, over local standard streams.
internal sealed class RunnerClient : IDisposable
{
    public static string Published => Path.GetFullPath(Environment.GetEnvironmentVariable("ATE_RUNNER_EXE") ??
        (OperatingSystem.IsWindows() ? "build/managed/publish/Ate.Runner/release/Ate.Runner.exe"
            : "build/managed/publish/Ate.Runner/release_linux-x64/Ate.Runner"));
    public Process Process { get; }
    private readonly Task<string> _errors;
    private bool _disposed;

    internal RunnerClient(string storage, string? executable = null, string? profile = null)
    {
        var binary = Path.GetFullPath(executable ?? Published);
        var info = new ProcessStartInfo(binary)
        {
            WorkingDirectory = Path.GetDirectoryName(binary)!,
            UseShellExecute = false, CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (profile != null)
        {
            info.ArgumentList.Add("--stations");
            info.ArgumentList.Add(Path.GetFullPath(profile));
        }
        info.ArgumentList.Add("--session");
        info.ArgumentList.Add(Path.GetFullPath(storage));
        Process = Process.Start(info) ?? throw new IOException("Cannot start Runner");
        _errors = Process.StandardError.ReadToEndAsync();
    }

    public RunnerReply Request(string action, string? path = null, string[]? serials = null, bool expected = true, int timeout = 45,
        string? station = null)
    {
        Process.StandardInput.WriteLine(station == null
            ? JsonSerializer.Serialize(new { Action = action, Path = path, Serials = serials })
            : JsonSerializer.Serialize(new { Action = action, Path = path, Serials = serials, Station = station }));
        Process.StandardInput.Flush();
        string? text = Process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(timeout)).GetAwaiter().GetResult();
        if (text == null) throw new IOException("Runner closed: " + _errors.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult());
        var reply = JsonSerializer.Deserialize<RunnerReply>(text) ?? throw new InvalidDataException(text);
        if (reply.Ok != expected) throw new InvalidOperationException($"Unexpected response to {action}: {reply}");
        return reply;
    }

    public RunnerReply Load(string path, bool expected = true) => Request("load", Path.GetFullPath(path), expected: expected);
    public RunnerReply Scan(string prefix) => Request("scan", serials: "ABCD".Select(s => prefix + s).ToArray());
    public void Prepare(string prefix)
    {
        var state = Scan(prefix);
        for (int i = 0; i < 4 && state.NeedsCheck; i++) state = Request("confirm");
        if (state.NeedsCheck || state.Running) throw new Exception("Check workflow incomplete");
    }
    public void Next()
    {
        if (Request("status").ReceiptPending) Request("review");
        Request("next");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!Process.HasExited)
            {
                Request("exit", timeout:10);
                if (!Process.WaitForExit(10000)) throw new TimeoutException("Runner did not exit");
            }
            if (Process.ExitCode != 0) throw new Exception($"Runner exit {Process.ExitCode}, {_errors.GetAwaiter().GetResult()}");
        }
        finally
        {
            if (!Process.HasExited) { Process.Kill(entireProcessTree:true); Process.WaitForExit(); }
            Process.Dispose();
        }
    }
}
