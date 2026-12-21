using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Ate.Remote;
using static Ate.Remote.Protocol;

namespace Ate.Runner;

internal sealed class Peer(TcpClient socket, CancellationToken stop)
{
    internal Guid Id { get; } = Guid.NewGuid();
    internal string Name { get; set; } = "";
    internal bool Dynamic { get; set; }
    internal bool FlowDebug { get; set; }
    internal IPAddress Address { get; } = ((IPEndPoint)socket.Client.RemoteEndPoint!).Address;
    internal CancellationToken Closed => stop;
    internal bool Live => !Closed.IsCancellationRequested;
    internal Guid SubscriptionId;
    internal string? Filter;
    internal long After;
    internal long Revision;
    internal long Policy;
    internal HashSet<Guid> DebugBatches { get; } = [];
    internal HashSet<Guid> Queried { get; } = [];
    private readonly Channel<(byte[] Bytes, long? Policy)> _output =
        Channel.CreateBounded<(byte[], long?)>(new BoundedChannelOptions(12) { SingleReader = true });

    internal void Send(Reply response, long? policy = null)
    {
        byte[] bytes;
        try { bytes = Encode(response); }
        catch (RemoteError) { bytes = Encode(new Reply(response.RequestId, "FrameSize", Json(new Empty()))); }
        if (!_output.Writer.TryWrite((bytes, policy))) socket.Dispose();
    }

    internal async Task Writer(Func<long> policy)
    {
        var stream = socket.GetStream();
        await foreach (var item in _output.Reader.ReadAllAsync(stop))
        {
            if (item.Policy != null && item.Policy != policy())
            {
                // A reader with an obsolete grant must never receive queued data.
                socket.Dispose();
                return;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            await stream.WriteAsync(item.Bytes, timeout.Token);
        }
    }
}

// One bound address and one activation. Not reused across disable/enable.
internal sealed class RunnerListener : IDisposable
{
    private readonly RemoteAccess _access;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<TcpClient, byte> _connections = new();
    internal Target Target { get; }
    internal IPEndPoint Endpoint { get; }

    internal RunnerListener(RemoteAccess access, RunnerInstance instance, IPAddress address, int port)
    {
        _access = access;
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.IsIPv4MappedToIPv6 ||
            port is < 1 or > 65535) throw new ArgumentException("请指定本机网卡地址和有效端口。");
        _listener = new(address, port);
        try
        {
            _listener.ExclusiveAddressUse = true;
            _listener.Start(32);
        }
        catch { _listener.Stop(); throw; }
        Endpoint = (IPEndPoint)_listener.LocalEndpoint;
        Target = new(instance.Id, instance.BootId, Guid.NewGuid());
    }

    internal void Start()
    {
        _ = Accept(_stop.Token);
        _ = Pump(_stop.Token);
    }

    private async Task Accept(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var socket = await _listener.AcceptTcpClientAsync(stop);
                if (stop.IsCancellationRequested || _connections.Count >= 24) { socket.Dispose(); continue; }
                _connections.TryAdd(socket, 0);
                _ = Serve(socket, stop);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException)
            {
                if (!stop.IsCancellationRequested) await Task.Delay(100);
            }
        }
    }

    private async Task Pump(CancellationToken stop)
    {
        try
        {
            using var clock = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
            while (await clock.WaitForNextTickAsync(stop))
                await _access.Post(this, () => { _access.Tick(); return true; }).WaitAsync(stop);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or RemoteError) { }
    }

    private async Task Serve(TcpClient socket, CancellationToken stop)
    {
        using var done = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var close = done.Token.Register(socket.Dispose);
        Peer? peer = null;
        try
        {
            socket.NoDelay = true;
            var stream = socket.GetStream();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var first = await Receive<Command>(stream, timeout.Token);
            Require(first.RequestId != Guid.Empty, "InvalidRequest");
            if (first.Method == "Transfer")
            {
                Require(first.Target == Target, "TargetChanged");
                await _access.Transfer(this, first, socket, stop);
                return;
            }
            if (first.Method != "Hello" || first.Target != null) throw new RemoteError("HandshakeRequired");
            peer = new(socket, done.Token);
            try
            {
                var hello = first.Data.As<Hello>();
                var welcome = await _access.Post(this, () => _access.Join(peer, hello));
                await Protocol.Send(stream, new Reply(first.RequestId, null, Json(welcome)), timeout.Token);
            }
            catch (RemoteError e)
            {
                await Protocol.Send(stream, new Reply(first.RequestId, e.Code, Json(new Empty())), timeout.Token);
                return;
            }
            var read = Reader(peer, stream, done.Token);
            var write = peer.Writer(() => _access.Policy);
            await Task.WhenAny(read, write);
            done.Cancel();
            await Task.WhenAll(read, write);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Local diagnostics are deliberately never reflected as wire errors.
            _access.Audit("ConnectionClosed", peer?.Id, e.GetType().Name);
        }
        finally
        {
            done.Cancel();
            _connections.TryRemove(socket, out _);
            socket.Dispose();
            if (peer != null && !stop.IsCancellationRequested)
            {
                try { await _access.Post(this, () => { _access.Leave(peer); return true; }); }
                catch (Exception e) when (e is RemoteError or ObjectDisposedException or InvalidOperationException) { }
            }
        }
    }

    private async Task Reader(Peer peer, Stream stream, CancellationToken stop)
    {
        // Keep receiving while validation runs so EOF promptly invalidates
        // outstanding operations. Only the dispatcher can mutate host state.
        var pending = new List<Task>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var command = await Receive<Command>(stream, stop);
                Require(command.RequestId != Guid.Empty, "InvalidRequest");
                pending.RemoveAll(task => task.IsCompleted);
                Require(pending.Count < 8, "TooManyCommands");
                pending.Add(_access.Handle(this, peer, command));
            }
        }
        finally { stream.Dispose(); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        foreach (var socket in _connections.Keys) socket.Dispose();
        _stop.Dispose();
    }
}
