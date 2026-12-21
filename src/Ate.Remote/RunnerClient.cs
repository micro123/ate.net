using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ate.Remote;

internal sealed class RemoteClient : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly IPEndPoint _endpoint;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<Reply>> _awaiting = new();
    private readonly CancellationTokenSource _closed = new();
    internal Welcome Welcome { get; private set; } = null!;
    internal Target Target => Welcome.Target;
    internal event Action<Feed>? Updated;
    internal event Action? Disconnected;
    internal bool Connected => !_closed.IsCancellationRequested;
    internal CancellationToken Closed => _closed.Token;

    private RemoteClient(TcpClient tcp)
    {
        _tcp = tcp;
        var endpoint = (IPEndPoint)tcp.Client.RemoteEndPoint!;
        _endpoint = endpoint.Address.IsIPv4MappedToIPv6
            ? new(endpoint.Address.MapToIPv4(), endpoint.Port) : endpoint;
        _stream = tcp.GetStream();
        _ = Receive();
    }

    internal static async Task<RemoteClient> Connect(string host, int port, CancellationToken token = default,
        Hello? hello = null, Guid? expectedRunnerId = null, Guid? announcedListener = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        var tcp = new TcpClient { NoDelay = true };
        RemoteClient? client = null;
        try
        {
            await tcp.ConnectAsync(host, port, deadline.Token).ConfigureAwait(false);
            client = new(tcp);
            var welcome = await client.Call<Welcome>("Hello", hello ?? new Hello(Minor:1), deadline.Token).ConfigureAwait(false);
            Protocol.Require(welcome.Major == 1, "VersionMismatch");
            Protocol.Require(expectedRunnerId == null || expectedRunnerId == welcome.Target.RunnerId, "DifferentRunner");
            Protocol.Require(announcedListener == null || announcedListener == welcome.Target.ListenerId, "StaleDiscovery");
            Protocol.Require(welcome.Target.RunnerId != Guid.Empty && welcome.Target.BootId != Guid.Empty &&
                welcome.Target.ListenerId != Guid.Empty && welcome.FrameLimit > 0 && welcome.MaximumBytes > 0, "IncompleteSnapshot");
            Validate(welcome.Snapshot);
            client.Welcome = welcome;
            return client;
        }
        catch { client?.Dispose(); tcp.Dispose(); throw; }
    }

    internal static void Validate(Snapshot snapshot)
    {
        Protocol.Require(snapshot.StationIds.Length <= 256 && snapshot.ThroughSeq >= 0 &&
            snapshot.StationIds.All(id => !string.IsNullOrWhiteSpace(id)) &&
            snapshot.Stations.Select(s => s?.StationId).SequenceEqual(snapshot.StationIds) &&
            snapshot.StationIds.Distinct().Count() == snapshot.StationIds.Length &&
            snapshot.ScanOrder.Order(StringComparer.Ordinal).SequenceEqual(snapshot.StationIds.Order(StringComparer.Ordinal)) &&
            (snapshot.Effective == null || Protocol.IsDigest(snapshot.Effective.PackageId)), "IncompleteSnapshot");
    }

    internal async Task<T> Call<T>(string method, object data, CancellationToken token = default,
        Guid? requestId = null, Target? target = null) where T : class
    {
        var id = requestId ?? Guid.NewGuid();
        var request = new Command(method, id, method == "Hello" ? null : target ?? Target, Protocol.Json(data));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, _closed.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var response = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        Protocol.Require(_awaiting.TryAdd(id, response), "DuplicateRequest");
        try
        {
            await _writer.WaitAsync(deadline.Token).ConfigureAwait(false);
            try { await Protocol.Send(_stream, request, deadline.Token).ConfigureAwait(false); }
            catch { Dispose(); throw; }
            finally { _writer.Release(); }
            // A rejected handshake is followed immediately by EOF. Resolve
            // cancellation on the same completion as the received reply so a
            // later close cannot replace the peer's diagnostic.
            using var cancel = deadline.Token.Register(() => response.TrySetCanceled(deadline.Token));
            var reply = await response.Task.ConfigureAwait(false);
            if (reply.Error != null) throw new RemoteError(reply.Error);
            var value = reply.Data.As<T>();
            if (value is Snapshot snapshot) Validate(snapshot);
            if (value is Subscription subscription) Validate(subscription.Snapshot);
            return value;
        }
        finally { _awaiting.TryRemove(id, out _); }
    }

    private async Task Receive()
    {
        try
        {
            while (Connected)
            {
                var answer = await Protocol.Receive<Reply>(_stream, _closed.Token).ConfigureAwait(false);
                if (answer.RequestId == Guid.Empty)
                {
                    var update = answer.Data.As<Feed>();
                    Validate(update.Snapshot);
                    Updated?.Invoke(update);
                }
                else if (_awaiting.TryGetValue(answer.RequestId, out var result)) result.TrySetResult(answer);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or
            ObjectDisposedException or JsonException) { }
        finally { Dispose(); }
    }

    internal async Task<ReleaseInfo> Upload(byte[] bytes, string format, CancellationToken token = default,
        Action? verifying = null)
    {
        var id = Convert.ToHexString(SHA256.HashData(bytes));
        Protocol.Require(bytes.Length <= Welcome.MaximumBytes, "PackageTooLarge");
        var ready = await Call<UploadReady>("BeginUpload", new Upload(id, bytes.Length, format), token).ConfigureAwait(false);
        if (ready.Present != null)
        {
            Protocol.Require(ready.Present.PackageId == id, "PackageMismatch");
            return ready.Present;
        }
        var ticket = ready.Ticket ?? throw new RemoteError("UnknownTransfer");
        Protocol.Require(ticket.ObjectId == id && ticket.Length == bytes.Length && ticket.Direction == "upload", "TransferMismatch");
        await Transfer(ticket, bytes, token).ConfigureAwait(false);
        verifying?.Invoke();
        var result = await Call<ReleaseInfo>("CommitUpload", new Commit(ticket.TransferId), token).ConfigureAwait(false);
        Protocol.Require(result.PackageId == id, "PackageMismatch");
        return result;
    }

    internal async Task<byte[]> Download(ArtifactQuery query, CancellationToken token = default)
    {
        var ticket = await Call<Ticket>("Artifact", query, token).ConfigureAwait(false);
        Protocol.Require(ticket.Direction == "download" && ticket.Length is > 0 and <= 65_000_000, "TransferMismatch");
        var bytes = new byte[ticket.Length];
        await Transfer(ticket, bytes, token).ConfigureAwait(false);
        Protocol.Require(Convert.ToHexString(SHA256.HashData(bytes)) == ticket.ObjectId, "TransferMismatch");
        return bytes;
    }

    private async Task Transfer(Ticket ticket, byte[] bytes, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, _closed.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        using var tcp = new TcpClient(_endpoint.AddressFamily);
        await tcp.ConnectAsync(_endpoint, ct).ConfigureAwait(false);
        var stream = tcp.GetStream();
        var id = Guid.NewGuid();
        await Protocol.Send(stream, new Command("Transfer", id, Target, Protocol.Json(ticket)), ct).ConfigureAwait(false);
        if (ticket.Direction == "upload")
        {
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            tcp.Client.Shutdown(SocketShutdown.Send);
        }
        else await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        var ack = await Protocol.Receive<Reply>(stream, ct).ConfigureAwait(false);
        Protocol.Require(ack.RequestId == id && ack.Error == null, ack.Error ?? "TransferMismatch");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _closed.Cancel();
        _tcp.Dispose();
        Disconnected?.Invoke();
    }
    private int _disposed;
}
