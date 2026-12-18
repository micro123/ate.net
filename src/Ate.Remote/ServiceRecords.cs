using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Ate.Remote;

internal sealed record DiscoveryEntry(int Interface, string Instance, IPAddress[] Addresses, int Port,
    int? Major, string? Mode, Guid? ListenerId)
{
    internal bool Complete => Port != 0 && Addresses.Length > 0 && Major != null && Mode != null && ListenerId != null;

    internal bool StillMatches(DiscoveryEntry newer, IPAddress selected) =>
        Interface == newer.Interface && string.Equals(Instance, newer.Instance, StringComparison.OrdinalIgnoreCase) &&
        Port == newer.Port && Port > 0 && Addresses.Contains(selected) && newer.Addresses.Contains(selected) &&
        (Major == null || Major == newer.Major) && (Mode == null || Mode == newer.Mode) &&
        (ListenerId == null || ListenerId == newer.ListenerId);
}

// DNS-SD records for a single on-link service. DNS compression is accepted on
// input. Publication keeps the small packet uncompressed.
internal static class ServiceRecords
{
    internal const string Service = "_ate-runner._tcp.local";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal sealed record Resource(string Name, int Type, uint Ttl, string? Target = null,
        int Port = 0, string[]? Text = null, IPAddress? IP = null);
    internal sealed record Packet(bool Query, string[] Questions, Resource[] Records);

    private static void Word(Stream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, checked((ushort)value));
        stream.Write(buffer);
    }

    private static void Label(Stream stream, string label)
    {
        var bytes = Utf8.GetBytes(label);
        if (bytes.Length is < 1 or > 63) throw new InvalidDataException();
        stream.WriteByte((byte)bytes.Length);
        stream.Write(bytes);
    }

    private static void Name(Stream stream, string name)
    {
        foreach (var label in name.Split('.')) Label(stream, label);
        stream.WriteByte(0);
    }

    internal static byte[] Question(string name = Service, int type = 12)
    {
        using var output = new MemoryStream();
        foreach (int value in new[] {0,0,1,0,0,0}) Word(output, value);
        Name(output, name);
        Word(output, type);
        Word(output, 1);
        return output.ToArray();
    }

    internal static byte[] Announcement(IPEndPoint endpoint, Guid listener, string mode, bool goodbye = false)
    {
        string key = listener.ToString("N");
        var instance = "ATE-" + key[..12] + "." + Service;
        var host = "ate-" + key[..16] + ".local";
        using var output = new MemoryStream();
        foreach (int value in new[] {0,0x8400,0,4,0,0}) Word(output, value);
        void Record(string name, int type, Action<Stream> write)
        {
            Name(output, name);
            Word(output, type);
            Word(output, type == 12 ? 1 : 0x8001);
            Word(output, 0); Word(output, goodbye ? 0 : 120);
            using var value = new MemoryStream();
            write(value);
            Word(output, (int)value.Length);
            value.Position = 0;
            value.CopyTo(output);
        }
        Record(Service, 12, data => Name(data, instance));
        Record(instance, 33, data =>
        {
            Word(data, 0); Word(data, 0); Word(data, endpoint.Port);
            Name(data, host);
        });
        Record(instance, 16, data =>
        {
            foreach (var item in new[] {"txtvers=1","proto=1","mode=" + mode,"listen=" + key}) Label(data, item);
        });
        Record(host, endpoint.AddressFamily == AddressFamily.InterNetwork ? 1 : 28,
            data => data.Write(endpoint.Address.GetAddressBytes()));
        return output.ToArray();
    }

    internal static Packet Parse(byte[] bytes, int index)
    {
        int p = 0;
        ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || p + count > bytes.Length) throw new InvalidDataException();
            p += count;
            return bytes.AsSpan(p - count, count);
        }
        int Number() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        string Domain()
        {
            int restore = -1, length = 0;
            List<string> labels = [];
            for (int i = 0; i < 128; i++)
            {
                int start = p;
                int n = Take(1)[0];
                if (n == 0)
                {
                    if (restore != -1) p = restore;
                    return string.Join('.', labels);
                }
                if ((n & 192) == 192)
                {
                    int offset = ((n & 63) << 8) | Take(1)[0];
                    if (offset >= start || offset < 12) throw new InvalidDataException();
                    if (restore == -1) restore = p;
                    p = offset;
                    continue;
                }
                if (n > 63 || (length += n + 1) > 255) throw new InvalidDataException();
                var label = Utf8.GetString(Take(n));
                if (label.Any(char.IsControl)) throw new InvalidDataException();
                labels.Add(label);
            }
            throw new InvalidDataException();
        }
        Number();
        int flags = Number(), questions = Number(), count = Number() + Number() + Number();
        if (questions + count > 256 || (flags & 0x780f) != 0) throw new InvalidDataException();
        List<string> ask = [];
        List<Resource> result = [];
        for (int i = 0; i < questions; i++)
        {
            var name = Domain();
            int type = Number();
            if ((Number() & 0x7fff) == 1 && type is 1 or 28 or 12 or 16 or 33 or 255) ask.Add(name);
        }
        for (int i = 0; i < count; i++)
        {
            string name = Domain();
            int type = Number();
            int family = Number() & 0x7fff;
            uint ttl = BinaryPrimitives.ReadUInt32BigEndian(Take(4));
            int n = Number(), end = p + n;
            if (family != 1) { Take(n); continue; }
            switch (type)
            {
                case 12: result.Add(new(name, type, ttl, Domain())); break;
                case 33:
                    Take(4);
                    int port = Number();
                    result.Add(new(name, type, ttl, Domain(), port));
                    break;
                case 16:
                    List<string> items = [];
                    while (p < end) items.Add(Utf8.GetString(Take(Take(1)[0])));
                    result.Add(new(name, type, ttl, Text:items.ToArray()));
                    break;
                case 1 when n == 4:
                case 28 when n == 16:
                    var ip = new IPAddress(Take(n));
                    if (ip.IsIPv6LinkLocal) ip.ScopeId = index;
                    result.Add(new(name, type, ttl, IP:ip));
                    break;
                default: Take(n); break;
            }
            if (p != end) throw new InvalidDataException();
        }
        return new((flags & 0x8000) == 0, ask.ToArray(), result.ToArray());
    }
}

internal sealed class ServiceCache(int index, TimeProvider time)
{
    private readonly Dictionary<(string Name, int Type, string Key), (ServiceRecords.Resource Record, long Until)> _records = [];
    internal void Add(ServiceRecords.Packet packet)
    {
        if (packet.Query) return;
        foreach (var record in packet.Records)
        {
            var name = record.Name.ToLowerInvariant();
            if (record.Type == 12 && name != ServiceRecords.Service ||
                record.Type is 16 or 33 && !name.EndsWith("." + ServiceRecords.Service, StringComparison.Ordinal) ||
                record.IP != null && !name.EndsWith(".local", StringComparison.Ordinal)) continue;
            string key = record.Type == 12 ? record.Target!.ToLowerInvariant() : record.IP?.ToString() ?? "";
            if (record.Ttl == 0) _records.Remove((name, record.Type, key));
            else if (_records.Count < 512 || _records.ContainsKey((name, record.Type, key)))
                _records[(name, record.Type, key)] = (record, time.GetTimestamp() +
                    Math.Min(record.Ttl, 120) * time.TimestampFrequency);
        }
    }

    internal DiscoveryEntry[] List()
    {
        long now = time.GetTimestamp();
        foreach (var pair in _records.Where(p => p.Value.Until <= now).ToArray()) _records.Remove(pair.Key);
        var entries = new List<DiscoveryEntry>();
        foreach (var ptr in _records.Values.Where(v => v.Record.Type == 12))
        {
            string instance = ptr.Record.Target!;
            var name = instance.ToLowerInvariant();
            if (!name.EndsWith("." + ServiceRecords.Service, StringComparison.Ordinal)) continue;
            var srv = _records.GetValueOrDefault((name,33,"")).Record;
            var txt = _records.GetValueOrDefault((name,16,"")).Record?.Text ?? [];
            string? Value(string field) => txt.FirstOrDefault(t => t.StartsWith(field + "=", StringComparison.OrdinalIgnoreCase))?[(field.Length+1)..];
            bool supported = Value("txtvers") == "1";
            var addresses = _records.Values.Select(v => v.Record).Where(r => r.IP != null &&
                string.Equals(r.Name,srv?.Target,StringComparison.OrdinalIgnoreCase)).Select(r => r.IP!).Distinct().ToArray();
            entries.Add(new(index, instance, addresses, srv?.Port ?? 0,
                supported && int.TryParse(Value("proto"), out int major) ? major : null,
                supported && Value("mode") is "desktop" or "headless" ? Value("mode") : null,
                supported && Guid.TryParse(Value("listen"), out var id) ? id : null));
        }
        return entries.ToArray();
    }
}
