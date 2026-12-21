using SimpleSharp.Core.IO;
using SimpleSharp.Core.Processes;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Ate.Scripts;

internal sealed record ManagedStart(ManagedImage Image, string Station, string Serial, double Nominal,
    double[] Loads, DebugPlan? Debug);
internal sealed record ManagedCall(string Kind, double[]? Values = null, ScriptPause? Pause = null, string? Error = null);
internal sealed record ManagedReply(double Value = 0, DebugAction Step = DebugAction.Resume);

[JsonSerializable(typeof(ManagedStart))]
[JsonSerializable(typeof(ManagedCall))]
[JsonSerializable(typeof(ManagedReply))]
internal sealed partial class ManagedWireContext : JsonSerializerContext
{
    internal static ManagedWireContext Strict { get; } = new(new JsonSerializerOptions(RunPackage.Strict));
}

// Only this process loads a user assembly. The parent supplies the exact validated snapshot
// over anonymous pipes. Project paths and compilation services are not part of the protocol.
internal sealed class ManagedWorker : IAsyncDisposable
{
    private readonly InteractiveProcess _process;
    private readonly Stream _input, _output;
    private readonly DebugPoint? _debug;

    internal ManagedWorker(DebugPoint? debug)
    {
        _debug = debug;
        _process = InteractiveProcess.Start(new ProcessStartInfo(ScriptWorker.Executable())
        {
            ArgumentList = { "--managed-worker" }
        }, maximumErrorChars: 0);
        _input = _process.StandardInput.BaseStream;
        _output = _process.StandardOutput.BaseStream;
    }

    private static ManagedWireContext Wire => ManagedWireContext.Strict;
    private static readonly LengthPrefixedFrames StartFrames = new(ManagedImage.MaxBytes);
    private static readonly LengthPrefixedFrames ReplyFrames = new(4096);
    private static readonly LengthPrefixedFrames CallFrames = new(128 * 1024);

    private ValueTask Reply(ManagedReply reply, CancellationToken token) =>
        ReplyFrames.WriteAsync(_input, JsonSerializer.SerializeToUtf8Bytes(reply, Wire.ManagedReply), token, flush: true);

    private static T Decode<T>(byte[] bytes, JsonTypeInfo<T> message) =>
        JsonSerializer.Deserialize(bytes, message) ?? throw new InvalidDataException("C# 工作进程消息为空。");

    private async Task<ManagedCall> ReadCall(CancellationToken token)
    {
        byte[] bytes;
        try { bytes = await CallFrames.ReadAsync(_output, token).ConfigureAwait(false); }
        catch (InvalidDataException error) { throw new InvalidDataException("C# 工作进程消息大小无效。", error); }
        return Decode(bytes, Wire.ManagedCall);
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
            if (start != null)
                await StartFrames.WriteAsync(_input, JsonSerializer.SerializeToUtf8Bytes(start, Wire.ManagedStart), deadline.Token, flush: true);
            else await Reply(new(reply), deadline.Token);
            while (true)
            {
                var request = await ReadCall(deadline.Token);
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
                await Reply(new(Step: action), deadline.Token);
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
    private async Task Shutdown()
    {
        var result = await _process.StopAsync(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        result.RequireExit();
    }

    public async ValueTask DisposeAsync()
    {
        try { await Shutdown().ConfigureAwait(false); }
        finally { await _process.DisposeAsync().ConfigureAwait(false); }
    }

    internal static async Task<int> Serve()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        Console.SetOut(TextWriter.Null);
        Console.SetIn(TextReader.Null);
        // Only the child owns this output. The host still uses asynchronous
        // pipes with a deadline and an independent cancellation signal.
        void Send(ManagedCall call) => CallFrames.Write(output, JsonSerializer.SerializeToUtf8Bytes(call, Wire.ManagedCall), flush: true);
        try
        {
            byte[] bytes;
            try { bytes = StartFrames.Read(input); }
            catch (InvalidDataException error) { throw new InvalidDataException("C# 工作进程消息大小无效。", error); }
            var run = Decode(bytes, Wire.ManagedStart);
            var stop = new CancellationTokenSource();
            // Keep observing EOF even while a script is awaiting something
            // other than a reply. A blocked pipe must not occupy a pool thread.
            var replies = new BlockingCollection<ManagedReply>(1);
            var reader = new Thread(() =>
            {
                try
                {
                    while (true) replies.Add(Decode(ReplyFrames.Read(input), Wire.ManagedReply));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    _ = stop.CancelAsync();
                }
            }) { IsBackground = true, Name = "Managed replies" };
            reader.Start();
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
                    Send(request);
                    return replies.Take(stop.Token);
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
            Send(new("done"));
            return 0;
        }
        catch (Exception ex)
        {
            var error = ex.GetBaseException();
            var frame = new StackTrace(error, true).GetFrames().FirstOrDefault(f => f.GetFileLineNumber() > 0 &&
                f.GetMethod()?.Module.Assembly.GetName().Name is "Meter" or "LoadSweep");
            string source = frame == null ? "" : $"{frame.GetFileName()}:{frame.GetFileLineNumber()}  ";
            try { Send(new("error", Error: source + error.Message[..Math.Min(error.Message.Length, 1024)])); }
            catch (IOException) { }
            return 1;
        }
    }
}
