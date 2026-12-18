using System.Net.Sockets;
using System.Security.Cryptography;
using Ate.Remote;
using static Ate.Remote.Protocol;

namespace Ate.Runner;

internal sealed partial class RemoteAccess
{
    private sealed class TransferSlot(Peer owner, Ticket ticket, long started, string? path = null, string? format = null,
        byte[]? download = null)
    {
        internal readonly Peer Owner = owner;
        internal readonly Ticket Ticket = ticket;
        internal readonly long Started = started;
        internal readonly string? Path = path;
        internal readonly string? Format = format;
        internal readonly byte[]? Download = download;
        internal readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(owner.Closed);
        internal bool Claimed, Ready, Checking;
    }
    private readonly Dictionary<Guid, TransferSlot> _transfers = [];

    private UploadReady BeginUpload(Peer owner, Upload command)
    {
        Require(owner.Dynamic, "CapabilityMissing");
        Require(command.Length is > 0 and <= RunPackage.MaximumBytes && IsDigest(command.PackageId), "InvalidPackageId");
        Require(command.Format is "ATE.NET/Visual/1" or "ATE.NET/Visual/2" or RunPackage.Format, "FormatUnsupported");
        Require(command.Format != RunPackage.Format || command.Length <= 5_000_000, "PackageTooLarge");
        if (Library.Find(command.PackageId) is { } known)
        {
            Require(known.Format == command.Format, "FormatUnsupported");
            return new(null, known);
        }
        long reserved = _transfers.Values.Sum(s => (long)s.Ticket.Length);
        Require(_transfers.Count < 4 && !_transfers.Values.Any(t => t.Owner == owner), "TransferBusy");
        Require(Library.Count + _transfers.Count < PackageLibrary.CandidateLimit &&
            Library.Bytes + reserved + command.Length <= PackageLibrary.Quota, "Quota");
        Directory.CreateDirectory(Library.Staging);
        var disk = DriveInfo.GetDrives().Where(d => Library.Staging.StartsWith(d.RootDirectory.FullName,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            .MaxBy(d => d.RootDirectory.FullName.Length);
        Require(disk != null && disk.AvailableFreeSpace >= reserved + command.Length + 128_000_000, "DiskSpace");
        var id = Guid.NewGuid();
        var ticket = new Ticket(id, command.PackageId, "upload", command.Length);
        var path = Path.Combine(Library.Staging, id.ToString("N") + ".part");
        _transfers.Add(id, new(owner, ticket, _time.GetTimestamp(), path, command.Format));
        return new(ticket, null);
    }

    private void Delete(TransferSlot slot)
    {
        if (!_transfers.Remove(slot.Ticket.TransferId)) return;
        slot.Stop.Cancel();
        slot.Stop.Dispose();
        if (slot.Path != null) Clean(slot.Path);
    }

    private static void Clean(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // retried on next startup
    }

    private void ExpireTransfers()
    {
        foreach (var slot in _transfers.Values.Where(s => !s.Owner.Live ||
            _time.GetElapsedTime(s.Started) > TimeSpan.FromSeconds(90)).ToArray()) Delete(slot);
    }
    private void RevokeTransfers(Peer peer)
    {
        foreach (var slot in _transfers.Values.Where(t => t.Owner == peer).ToArray()) Delete(slot);
    }
    private void RevokeDownloads()
    {
        foreach (var slot in _transfers.Values.Where(t => t.Download != null).ToArray()) Delete(slot);
    }
    private void ResetTransfers()
    {
        foreach (var slot in _transfers.Values.ToArray()) Delete(slot);
    }

    private async Task<ReleaseInfo> CommitUpload(RunnerListener listener, Peer peer, Commit command)
    {
        var slot = await Post(listener, () =>
        {
            if (!_transfers.TryGetValue(command.UploadId, out var item) || item.Owner != peer || item.Path == null ||
                !item.Ready || item.Checking) throw new RemoteError("UnknownTransfer");
            item.Checking = true;
            return item;
        });
        try
        {
            var image = await Task.Run(() => PackageLibrary.Verify(slot.Path!, slot.Ticket.ObjectId, peer.Closed), peer.Closed);
            Require(slot.Format == image.Package.FormatName && image.Bytes.Length == slot.Ticket.Length, "PackageMismatch");
            return await Post(listener, () =>
            {
                Require(peer.Live && _transfers.ContainsKey(command.UploadId), "UnknownTransfer");
                Library.Store(image, slot.Path);
                Audit("Candidate", command.UploadId, image.Info.PackageId);
                return image.Info;
            });
        }
        finally
        {
            Clean(slot.Path!);
            await Post(listener, () => { Delete(slot); return true; });
        }
    }

    internal async Task Transfer(RunnerListener listener, Command command, TcpClient socket, CancellationToken stop)
    {
        var ticket = command.Data.As<Ticket>();
        var (slot, pending) = await Post(listener, () =>
        {
            if (!_transfers.TryGetValue(ticket.TransferId, out var item) || item.Claimed || !item.Owner.Live ||
                item.Ticket != ticket) throw new RemoteError("UnknownTransfer");
            item.Claimed = true;
            return (item, item.Stop.Token);
        });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop, pending);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var cancel = token.Register(socket.Dispose);
        var stream = socket.GetStream();
        bool complete = false;
        try
        {
            if (slot.Path is { } path)
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    var buffer = new byte[65536];
                    for (int left = ticket.Length; left > 0;)
                    {
                        int n = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, left)), token);
                        Require(n != 0, "ShortUpload");
                        hash.AppendData(buffer, 0, n);
                        await file.WriteAsync(buffer.AsMemory(0, n), token);
                        left -= n;
                    }
                    Require(await stream.ReadAsync(buffer.AsMemory(0, 1), token) == 0, "LongUpload");
                    Require(Convert.ToHexString(hash.GetHashAndReset()) == ticket.ObjectId, "PackageMismatch");
                    file.Flush(true);
                }
                await Post(listener, () =>
                {
                    Require(_transfers.ContainsKey(ticket.TransferId) && slot.Owner.Live, "UnknownTransfer");
                    slot.Ready = true;
                    return true;
                });
            }
            else await stream.WriteAsync(slot.Download!, token);
            await Protocol.Send(stream, new Reply(command.RequestId, null, Json(new Empty())), token);
            complete = true;
        }
        finally
        {
            if (!complete || slot.Path == null)
            {
                if (slot.Path != null) Clean(slot.Path);
                if (!stop.IsCancellationRequested) await Post(listener, () => { Delete(slot); return true; });
            }
        }
    }
}
