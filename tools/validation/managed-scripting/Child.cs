using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

internal sealed class Child : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task<string> _errors;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    internal Child(string runtime, string role, string? python = null, string? driver = null)
    {
        var start = new ProcessStartInfo(python ?? Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        string[] args = python == null
            ? ["exec", "--runtimeconfig", runtime, "ScriptWorker.dll", role]
            : ["-I", "-B", driver!];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        _process = Process.Start(start)!;
        _errors = _process.StandardError.ReadToEndAsync();
    }

    internal async Task Send(Frame message, CancellationToken token) =>
        await _process.StandardInput.WriteLineAsync(message.Encode().AsMemory(), token).WaitAsync(Timeout, token);

    internal async Task<Frame> Receive(CancellationToken token)
    {
        var line = await _process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(Timeout, token);
        if (line == null) throw new EndOfStreamException(await _errors.WaitAsync(Timeout, token));
        return Frame.Read(line);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _process.StandardInput.Close();
            await _process.WaitForExitAsync().WaitAsync(Timeout);
            if (_process.ExitCode != 0)
                throw new InvalidOperationException($"Worker exit {_process.ExitCode}: {await _errors}");
        }
        finally
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync().WaitAsync(Timeout);
            _process.Dispose();
        }
    }
}
