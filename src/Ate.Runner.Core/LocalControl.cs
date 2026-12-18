using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Ate.Runner;

// .NET maps local named pipes to Unix-domain sockets on Linux. No TCP fallback.
internal sealed class LocalControl : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop = new();
    internal LocalControl(RunnerHost host)
    {
        _pipe = new NamedPipeServerStream(host.Instance.Pipe, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _ = Serve(host, _stop.Token);
    }

    private async Task Serve(RunnerHost host, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _pipe.WaitForConnectionAsync(token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var reader = new StreamReader(_pipe, Encoding.UTF8, leaveOpen:true);
                using var writer = new StreamWriter(_pipe, new UTF8Encoding(false), leaveOpen:true);
                var text = await reader.ReadLineAsync(timeout.Token);
                if (text == null || text.Length > 4096) continue;
                string reply;
                bool exit = false;
                try
                {
                    var args = JsonSerializer.Deserialize<string[]>(text) ?? [];
                    reply = await host.Bench.Invoke(() => host.Manage(args)).WaitAsync(timeout.Token);
                    exit = args is ["exit"];
                }
                catch (Exception error) { reply = JsonSerializer.Serialize(new { Error = error.Message }); }
                await writer.WriteLineAsync(reply.AsMemory(), timeout.Token);
                await writer.FlushAsync(timeout.Token);
                if (exit) host.RequestExit();
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                if (token.IsCancellationRequested) break;
            }
            finally
            {
                if (!token.IsCancellationRequested && _pipe.IsConnected) _pipe.Disconnect();
            }
        }
    }

    internal static async Task<int> Send(string storage, string[] args)
    {
        var id = Durable.Read<Guid>(Path.Combine(RunnerPaths.State(storage), "runner.json"));
        using var pipe = new NamedPipeClientStream(".", "ate-runner-" + id.ToString("N"), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await pipe.ConnectAsync(2000, timeout.Token);
        using var reader = new StreamReader(pipe);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(args));
        string result = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("管理连接已断开。");
        Console.WriteLine(result);
        using var json = JsonDocument.Parse(result);
        return json.RootElement.TryGetProperty("Error", out _) ? 2 : 0;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _pipe.Dispose();
        _stop.Dispose();
    }
}
