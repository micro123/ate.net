using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Ate.Remote;

internal sealed record NetworkLink(int Index, string Name, IPAddress Address, bool Multicast)
{
    internal static NetworkLink[] Available()
    {
        var links = new List<NetworkLink>();
        foreach (var card in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            var props = card.GetIPProperties();
            foreach (var endpoint in props.UnicastAddresses)
            {
                var address = endpoint.Address;
                if (address.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)) continue;
                var index = address.AddressFamily == AddressFamily.InterNetwork
                    ? props.GetIPv4Properties()?.Index : props.GetIPv6Properties()?.Index;
                if (index == null) continue;
                links.Add(new(index.Value, card.Name, address, card.SupportsMulticast && !IPAddress.IsLoopback(address)));
            }
        }
        return links.ToArray();
    }
}

// A single, explicitly selected local interface. Link discovery never probes
// host ranges and never starts a TCP connection.
internal sealed class Discovery : IDisposable
{
    private readonly Socket _socket;
    private readonly IPEndPoint _group;
    private readonly NetworkLink _link;
    private readonly CancellationTokenSource _stop = new();
    private readonly byte[]? _goodbye;
    private readonly byte[] _message;
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<DiscoveryEntry[]>? _changed;
    private readonly Action? _failed;
    private readonly ServiceCache _cache;
    private readonly Lock _gate = new();
    private bool _disposed;

    private Discovery(NetworkLink link, IPEndPoint? endpoint, Guid id, string mode,
        Action<DiscoveryEntry[]>? changed, Action? failed)
    {
        if (!link.Multicast) throw new InvalidOperationException("仅支持手动连接。");
        _link = link;
        _cache = new(link.Index, TimeProvider.System);
        _changed = changed;
        _failed = failed;
        bool ipv6 = link.Address.AddressFamily == AddressFamily.InterNetworkV6;
        var multicast = IPAddress.Parse(ipv6 ? "ff02::fb" : "224.0.0.251");
        if (ipv6) multicast.ScopeId = link.Index;
        _group = new(multicast, 5353);
        _socket = new(link.Address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _socket.ExclusiveAddressUse = false;
            _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            var level = ipv6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP;
            _socket.SetSocketOption(level, SocketOptionName.PacketInformation, true);
            _socket.Bind(new IPEndPoint(ipv6 ? IPAddress.IPv6Any : IPAddress.Any, 5353));
            if (ipv6)
            {
                _socket.SetSocketOption(level, SocketOptionName.MulticastInterface, link.Index);
                _socket.SetSocketOption(level, SocketOptionName.AddMembership, new IPv6MulticastOption(multicast, link.Index));
            }
            else
            {
                _socket.SetSocketOption(level, SocketOptionName.MulticastInterface, link.Address.GetAddressBytes());
                _socket.SetSocketOption(level, SocketOptionName.AddMembership, new MulticastOption(multicast, link.Address));
            }
            _socket.SetSocketOption(level, SocketOptionName.MulticastTimeToLive, 255);
            if (endpoint != null)
            {
                _message = ServiceRecords.Announcement(endpoint, id, mode);
                _goodbye = ServiceRecords.Announcement(endpoint, id, mode, true);
                foreach (var record in ServiceRecords.Parse(_message, link.Index).Records) _names.Add(record.Name);
            }
            else _message = ServiceRecords.Question();
            _socket.SendTo(_message, _group);
            _ = Listen(_stop.Token);
            _ = Refresh(_stop.Token);
        }
        catch { _socket.Dispose(); throw; }
    }

    internal static Discovery Publish(IPEndPoint endpoint, Guid listenerId, string mode, Action failed)
    {
        var link = NetworkLink.Available().SingleOrDefault(n => n.Address.Equals(endpoint.Address));
        if (link == null) throw new InvalidOperationException("没有可用网卡。");
        return new(link, endpoint, listenerId, mode, null, failed);
    }

    internal static Discovery Browse(NetworkLink link, Action<DiscoveryEntry[]> changed, Action? failed = null) =>
        new(link, null, Guid.Empty, "", changed, failed);

    private async Task Listen(CancellationToken token)
    {
        var buffer = new byte[9000];
        long last = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                EndPoint any = new IPEndPoint(_link.Address.AddressFamily == AddressFamily.InterNetwork ?
                    IPAddress.Any : IPAddress.IPv6Any, 0);
                var read = await _socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, any, token);
                if (read.PacketInformation.Interface != _link.Index || read.ReceivedBytes < 12 ||
                    read.RemoteEndPoint is not IPEndPoint { Port:5353 } || read.SocketFlags.HasFlag(SocketFlags.Truncated)) continue;
                ServiceRecords.Packet data;
                try { data = ServiceRecords.Parse(buffer[..read.ReceivedBytes], _link.Index); }
                catch (Exception e) when (e is DecoderFallbackException or InvalidDataException) { continue; }
                if (_changed != null)
                {
                    if (!data.Query) lock (_gate) _cache.Add(data);
                }
                else if (data.Query && data.Questions.Any(_names.Contains) && Environment.TickCount64 - last >= 250)
                {
                    last = Environment.TickCount64;
                    await _socket.SendToAsync(_message, SocketFlags.None, _group, token);
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        { if (!token.IsCancellationRequested) _failed?.Invoke(); }
    }

    private async Task Refresh(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            int tick = 0;
            while (await timer.WaitForNextTickAsync(token))
            {
                if (++tick == 2 || tick % 120 == 0 || _changed != null && tick % 10 == 0)
                    await _socket.SendToAsync(_message, SocketFlags.None, _group, token);
                if (_changed == null) continue;
                DiscoveryEntry[] rows;
                lock (_gate) rows = _cache.List();
                _changed(rows);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        { if (!token.IsCancellationRequested) _failed?.Invoke(); }
    }

    internal static async Task<DiscoveryEntry> Resolve(NetworkLink link, DiscoveryEntry original, IPAddress selected,
        CancellationToken token)
    {
        var found = new TaskCompletionSource<DiscoveryEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lookup = Browse(link, rows =>
        {
            if (rows.FirstOrDefault(r => r.Instance == original.Instance && r.Addresses.Length > 0 && r.Port > 0) is { } row)
                found.TrySetResult(row);
        });
        var entry = await found.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
        Protocol.Require(original.StillMatches(entry, selected), "StaleDiscovery");
        return entry;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        if (_goodbye != null)
            try { _socket.SendTo(_goodbye, _group); }
            catch (SocketException) { }
        _socket.Dispose();
        _stop.Dispose();
    }
}
