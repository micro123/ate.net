using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading.Channels;

namespace Ate.Scripts;

internal sealed record ManagedStart(ManagedImage Image, string Station, string Serial, double Nominal,
    double[] Loads, DebugPlan? Debug);
internal sealed record ManagedCall(string Kind, double[]? Values = null, ScriptPause? Pause = null, string? Error = null);
internal sealed record ManagedReply(double Value = 0, DebugAction Step = DebugAction.Resume);

// Only this process loads a user assembly. The parent supplies the exact validated snapshot
// over anonymous pipes. Project paths and compilation services are not part of the protocol.
internal sealed class ManagedWorker : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Stream _input, _output;
    private readonly DebugPoint? _debug;
    private readonly object _gate = new();
    private Task? _shutdown;

    internal ManagedWorker(DebugPoint? debug)
    {
        _debug = debug;
        _process = Process.Start(new ProcessStartInfo(ScriptWorker.Executable())
        {
            ArgumentList = { "--managed-worker" }, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        }) ?? throw new IOException("无法启动 C# 仿真进程。");
        _input = _process.StandardInput.BaseStream;
        _output = _process.StandardOutput.BaseStream;
    }

    private static async Task Write<T>(Stream stream, T item, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(item);
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        await stream.WriteAsync(length, token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static async Task<T> Read<T>(Stream stream, int maximum, CancellationToken token)
    {
        byte[] length = new byte[4];
        await stream.ReadExactlyAsync(length, token).ConfigureAwait(false);
        int n = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (n < 1 || n > maximum) throw new InvalidDataException("C# 工作进程消息大小无效。");
        var bytes = new byte[n];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, RunPackage.Strict) ?? throw new InvalidDataException("C# 工作进程消息为空。");
    }

    internal async Task<ManagedCall> Next(ManagedStart? start, double reply, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        var remaining = TimeSpan.FromSeconds(8);
        deadline.CancelAfter(remaining);
        using var registration = deadline.Token.Register(() => _ = Shutdown());
        long since = Stopwatch.GetTimestamp();
        try
        {
            if (start != null) await Write(_input, start, deadline.Token);
            else await Write(_input, new ManagedReply(reply), deadline.Token);
            while (true)
            {
                var request = await Read<ManagedCall>(_output, 128 * 1024, deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                if (request.Kind == "error") throw new InvalidDataException(request.Error ?? "C# 执行失败。");
                if (request.Kind != "pause") return request;
                if (_debug == null || request.Pause == null) throw new InvalidDataException("未请求 C# 调试。");
                deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                remaining -= Stopwatch.GetElapsedTime(since);
                if (remaining <= TimeSpan.Zero) throw new TimeoutException("C# 执行超时。");
                var action = await _debug.OnPause(request.Pause, token).WaitAsync(TimeSpan.FromMinutes(3), token);
                since = Stopwatch.GetTimestamp();
                deadline.CancelAfter(remaining);
                await Write(_input, new ManagedReply(Step: action), deadline.Token);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            await Shutdown();
            token.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested) throw new TimeoutException("C# 工作进程超过 8 秒未响应。", e);
            throw new InvalidDataException("C# 工作进程  " + e.Message, e);
        }
    }

    // The input pipe is also the lifetime signal. Give ordinary awaits a chance to
    // observe cancellation, then retire even a procedure that ignores its token.
    private Task Shutdown()
    {
        lock (_gate) return _shutdown ??= Task.Run(async () =>
        {
            try { _input.Close(); } catch (IOException) { }
            var exit = _process.WaitForExitAsync();
            try { await exit.WaitAsync(TimeSpan.FromMilliseconds(250)); }
            catch (TimeoutException)
            {
                try { _process.Kill(); }
                catch (InvalidOperationException) { }
                await exit;
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        try { await Shutdown().ConfigureAwait(false); }
        finally { _process.Dispose(); }
    }

    internal static async Task<int> Serve()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        Console.SetOut(TextWriter.Null);
        Console.SetIn(TextReader.Null);
        try
        {
            var run = await Read<ManagedStart>(input, ManagedImage.MaxBytes, default);
            var stop = new CancellationTokenSource();
            var replies = Channel.CreateBounded<ManagedReply>(1);
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                        await replies.Writer.WriteAsync(await Read<ManagedReply>(input, 4096, default));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    replies.Writer.TryComplete(e);
                    await stop.CancelAsync();
                }
            });
            static Assembly Load(ManagedBinary artifact)
            {
                using var bytes = new MemoryStream(Convert.FromBase64String(artifact.Dll), writable: false);
                using var symbols = new MemoryStream(Convert.FromBase64String(artifact.Pdb), writable: false);
                return AssemblyLoadContext.Default.LoadFromStream(bytes, symbols);
            }
            static object Create(ManagedBinary binary) => Activator.CreateInstance(Load(binary).GetType(binary.Entry, true)!)!;
            var image = run.Image;
            var sdk = Load(image.Sdk);
            int waiting = 0;
            ManagedReply Ask(ManagedCall request)
            {
                stop.Token.ThrowIfCancellationRequested();
                if (Interlocked.Exchange(ref waiting, 1) != 0)
                    throw new InvalidOperationException("同一工位不能同时发起多个 C# 仿真请求。");
                try
                {
                    Write(output, request, default).GetAwaiter().GetResult();
                    return replies.Reader.ReadAsync(stop.Token).AsTask().GetAwaiter().GetResult();
                }
                finally { Volatile.Write(ref waiting, 0); }
            }
            var debugger = run.Debug == null ? null : new ManagedDebugger(run.Debug, pause => Ask(new("pause", Pause: pause)).Step);
            Func<string,double[],double> exchange = (kind, values) => Ask(new(kind, values)).Value;
            Action<string,string,int,string[],object?[]>? trace = debugger == null ? null : debugger.Trace;
            // Constructors can call instrumented helpers before the procedure starts.
            if (trace != null)
                sdk.GetType("BenchSdk.Probe", true)!.GetField("Notify", BindingFlags.NonPublic | BindingFlags.Static)!
                    .SetValue(null, trace);
            var driver = Create(image.Driver);
            var procedure = Create(image.Procedure);
            var start = sdk.GetType("BenchSdk.Adapter", true)!.GetMethod("Start", BindingFlags.Public | BindingFlags.Static)!;
            await (Task)start.Invoke(null, [procedure, driver, run.Station, run.Serial, run.Nominal, run.Loads, exchange, trace, stop.Token])!;
            await Write(output, new ManagedCall("done"), default);
            return 0;
        }
        catch (Exception ex)
        {
            var error = ex.GetBaseException();
            var frame = new StackTrace(error, true).GetFrames().FirstOrDefault(f => f.GetFileLineNumber() > 0 &&
                f.GetMethod()?.Module.Assembly.GetName().Name is "Meter" or "LoadSweep");
            string source = frame == null ? "" : $"{frame.GetFileName()}:{frame.GetFileLineNumber()}  ";
            try { await Write(output, new ManagedCall("error", Error: source + error.Message[..Math.Min(error.Message.Length, 1024)]), default); }
            catch (IOException) { }
            return 1;
        }
    }
}
