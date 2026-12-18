using Ate.Remote;
using Ate.Visual;

namespace Ate.Runner;

// A bounded set of public scalar values, never a queue of NodeEvent graphs.
// Calling this from an engine worker has no dependency on GUI or network IO.
internal sealed class LiveFeed
{
    internal const int Capacity = 2048;
    private readonly Lock _gate = new();
    private readonly Queue<Sample> _events = new();
    private readonly Dictionary<(Guid Batch, string Station, string Node), Sample> _recent = [];
    private long _seq;
    private bool _enabled;

    internal void Reset(bool enabled)
    {
        lock (_gate)
        {
            _seq = 0;
            _events.Clear();
            _enabled = enabled;
        }
    }

    internal void ClearStale(IReadOnlySet<Guid> batches)
    {
        lock (_gate)
        {
            foreach (var key in _recent.Keys.Where(key => !batches.Contains(key.Batch)).ToArray())
                _recent.Remove(key);
        }
    }

    internal static string Unit(string? unit) => unit switch
    {
        "A" or "mA" or "V" or "mV" or "W" or "kW" or "kWh" or "VA" or "kVA" or "Hz" or "Ω"
            or "kΩ" or "%" or "s" or "ms" or "μs" or "°C" or "dB" or "deg" or "°" => unit,
        _ => ""
    };

    internal void Record(NodeEvent e)
    {
        if (e.Before || !double.IsFinite(e.Value) || !e.Block.HasOutput || e.Block.Id.Length > 80 ||
            e.Block.Kind is BlockKind.Component or BlockKind.Script || e.Invocation == Guid.Empty) return;
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            var sample = new Sample(_enabled ? ++_seq : 0, e.Batch, e.Run, e.Invocation, e.Station, e.Block.Id,
                e.Value, Unit(e.Block.Unit), e.ReadingVerdict.ToString(), now, e.Elapsed.TotalMilliseconds);
            var key = (e.Batch, e.Station, e.Block.Id);
            if (_recent.Count >= Capacity && !_recent.ContainsKey(key)) _recent.Remove(_recent.Keys.First());
            _recent[key] = sample;
            if (!_enabled) return;
            if (_events.Count >= Capacity) _events.Dequeue();
            _events.Enqueue(sample);
        }
    }

    internal long Cursor { get { lock (_gate) return _seq; } }

    internal (long Through, Sample[] Values, bool Gap) Read(string? station, long? after, IReadOnlySet<Guid> batches)
    {
        lock (_gate)
        {
            bool Visible(Sample s) => (station == null || station == s.StationId) && batches.Contains(s.BatchId);
            if (after == null || after < _seq - _events.Count || after > _seq)
            {
                var recent = _recent.Values.Where(Visible).OrderByDescending(s => s.Received).Take(96).Reverse()
                    .Select(s => s with { Seq = 0 }).ToArray();
                return (_seq, recent, after != null);
            }
            long through = after.Value;
            var items = new List<Sample>();
            foreach (var sample in _events)
            {
                if (sample.Seq <= after) continue;
                through = sample.Seq;
                if (Visible(sample)) items.Add(sample);
                if (items.Count == 96) break;
            }
            return (through, items.ToArray(), false);
        }
    }
}
