using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using SimpleSharp.TestEngine;
using static Ate.DataFiles.DataContainer;

namespace Ate.DataFiles;

internal sealed record AxisPoint(string Node, int Index, double Value, string Unit);
internal sealed record PlannedStep(int Index, string Node, AxisPoint[] Axes);
internal sealed record DataCall(Guid Id, string Path, string Iteration, int Attempt, int? Position,
    string? Node, TestStepState State, TestVerdict Verdict, DateTimeOffset? Finished);
internal sealed record DataSeries(string Key, string Title, string Unit, string Rule, LimitRange? Limits,
    double Start, double? PeriodMs, bool ExplicitTimes, int Count, Guid?[] Calls, TestVerdict[] Verdicts, Part[] Blocks);
internal sealed record StationData(RunSummary Summary, Guid? Campaign, string? Package, string? Profile, string PlanHash,
    DateTimeOffset Finished, bool ReportVerified, DataCall[] Calls, DataSeries[] Series, JournalIndex Log, Part[] PublicPages, string Origin, string? Calculation);
internal sealed record FileIndex(string Format, Guid Batch, DateTimeOffset Created, PlannedStep[] Plan, Part[] Stations);

internal sealed class PortableData : IDisposable
{
    internal const string Format = "ATE.NET/TestData/1";
    private readonly FileStream _file;
    private readonly ZipArchive _zip;
    private readonly object _gate = new();
    private readonly DateTime _stamp;
    internal FileIndex Index { get; }
    internal StationData[] Stations { get; }
    internal string Identity { get; }
    internal string Path => _file.Name;

    internal PortableData(string path, CancellationToken token = default)
    {
        _file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            _stamp = File.GetLastWriteTimeUtc(path);
            CheckDirectory(_file);
            _zip = new(_file, ZipArchiveMode.Read, true);
            var manifest = Read("manifest.json", MaxManifest);
            Index = Decode<FileIndex>(manifest);
            Require(Index.Format == Format && Index.Batch != Guid.Empty && Index.Stations.Length is > 0 and <= 256,
                "不支持此测试数据版本或运行数");
            Require(Index.Plan.Length <= 1000 && Index.Plan.Select((p, i) => p.Index == i &&
                p.Axes.All(a => a.Index >= 0 && double.IsFinite(a.Value))).All(v => v));
            Require(Index.Stations.Sum(p => (long)p.Bytes) <= 64 << 20);
            var members = new HashSet<string> { "manifest.json" };
            void Check(Part part, string expected, int limit)
            {
                Require(part.Name == expected && members.Add(expected) && part.Bytes > 0 && part.Bytes <= limit &&
                    part.Sha256.Length == 64 && part.Sha256.All(char.IsAsciiHexDigit) && _zip.GetEntry(expected)?.Length == part.Bytes);
            }
            var stations = new List<StationData>();
            var ids = new HashSet<Guid>();
            var names = new HashSet<string>();
            foreach (var part in Index.Stations)
            {
                token.ThrowIfCancellationRequested();
                Check(part, $"index/{stations.Count}", MaxBlock);
                var station = Decode<StationData>(Verified(part));
                var summary = station.Summary;
                var id = summary.Key.Run;
                Require(summary.Key.Batch == Index.Batch && id != Guid.Empty && ids.Add(id) && names.Add(summary.Station) &&
                    summary.Plan != null);
                var calls = new HashSet<Guid>();
                foreach (var c in station.Calls)
                {
                    Require(c.Id != Guid.Empty && calls.Add(c.Id));
                    if (c.Position is int pos) Require((uint)pos < Index.Plan.Length &&
                        (c.Node == null || Index.Plan[pos].Node == c.Node));
                }
                for (int s = 0; s < station.Series.Length; s++)
                {
                    var series = station.Series[s];
                    Require(series.Count is > 0 and <= 4000000 && series.Calls.Length is > 0 &&
                        (series.Calls.Length == series.Count || series.Calls.Length == 1) &&
                        series.Calls.All(c => !c.HasValue || calls.Contains(c.Value)) &&
                        (series.Verdicts.Length == 0 || series.Verdicts.Length == series.Count) &&
                        series.Limits?.Valid != false && series.PeriodMs is not <= 0 &&
                        (!series.ExplicitTimes || series.PeriodMs.HasValue) &&
                        double.IsFinite(series.Start + (series.Count - 1) * (series.PeriodMs ?? 1)));
                    int stride = series.ExplicitTimes ? 16 : 8;
                    long remaining = series.Count * stride;
                    for (int b = 0; b < series.Blocks.Length; b++)
                    {
                        var block = series.Blocks[b];
                        Check(block, $"{id:N}/samples/{s}/{b}", MaxBlock);
                        Require(block.Bytes == Math.Min(MaxBlock, remaining));
                        remaining -= block.Bytes;
                    }
                    Require(remaining == 0);
                }
                for (int i=0;i<station.PublicPages.Length;i++)
                    Check(station.PublicPages[i], $"{id:N}/values/{i}", MaxBlock);
                var log = station.Log;
                var (rows, bytes) = PortableJournal.Budget(Index.Stations.Length);
                Require(log.Read is >= 0 and <= 262144 && log.Kept >= 0 && log.Kept <= Math.Min(log.Read, rows) &&
                    log.Pages.Sum(p => (long)p.Count) == log.Kept && log.Counts.Length == 6 && log.Retained.Length == 6 &&
                    log.Counts.Sum(x => (long)x) == log.Read && log.Retained.Sum(x => (long)x) == log.Kept &&
                    log.Counts.Zip(log.Retained).All(p => p.Second >= 0 && p.First >= p.Second) &&
                    (log.Source != Coverage.Sealed || log.Total == log.Read) &&
                    log.Pages.Sum(p => (long)p.Block.Bytes) + JsonSerializer.SerializeToUtf8Bytes(log, Json).Length <= bytes);
                long last = 0;
                for (int i = 0; i < log.Pages.Length; i++)
                {
                    var p = log.Pages[i];
                    Check(p.Block, $"{id:N}/log/{i}", 128 << 10);
                    Require(p.Count is > 0 and <= 256 && p.First > last && p.Last <= log.Read &&
                        p.Last - p.First + 1 >= p.Count && p.Min <= p.Max);
                    last = p.Last;
                }
                stations.Add(station);
            }
            Require(members.Count == _zip.Entries.Count);
            Stations = [..stations];
            Identity = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Index with { Created = default }, Json)));
        }
        catch
        {
            _zip?.Dispose();
            _file.Dispose();
            throw;
        }
    }

    private byte[] Read(string name, int max)
    {
        lock (_gate)
        {
            Require(File.GetLastWriteTimeUtc(Path) == _stamp, "文件已更改，请重新打开");
            var entry = _zip.GetEntry(name) ?? throw new InvalidDataException("缺少数据块");
            Require(entry.Length > 0 && entry.Length <= max);
            using var stream = entry.Open();
            var bytes = new byte[(int)entry.Length];
            stream.ReadExactly(bytes);
            Require(stream.ReadByte() == -1);
            return bytes;
        }
    }

    private byte[] Verified(Part part)
    {
        var data = Read(part.Name, MaxBlock);
        Require(data.Length == part.Bytes && Convert.ToHexString(SHA256.HashData(data)) == part.Sha256, "测试数据块已损坏");
        return data;
    }

    internal PublicCell[] Values(StationData station,int page)
    {
        Require(Stations.Any(s => ReferenceEquals(s,station)));
        var values = Decode<PublicCell[]>(Verified(station.PublicPages[page]));
        var calls = station.Calls.Select(c => c.Id).ToHashSet();
        Require(values.Length is > 0 and <= 200 && values.All(v => v.Run == station.Summary.Key.Run && calls.Contains(v.Call)));
        return values;
    }

    internal IEnumerable<LogEvent> Events(StationData station, CancellationToken token = default)
    {
        Require(Stations.Any(s => ReferenceEquals(s, station)));
        var calls = station.Calls.Select(c => c.Id).ToHashSet();
        foreach (var page in station.Log.Pages)
        {
            token.ThrowIfCancellationRequested();
            var rows = Decode<LogEvent[]>(Verified(page.Block));
            Require(rows.Length == page.Count && rows[0].Sequence == page.First && rows[^1].Sequence == page.Last &&
                rows.Min(e => e.Utc) == page.Min && rows.Max(e => e.Utc) == page.Max &&
                rows.Zip(rows.Skip(1)).All(p => p.First.Sequence < p.Second.Sequence) &&
                rows.All(e => e.Run == station.Summary.Key.Run && (e.Invocation == null || calls.Contains(e.Invocation.Value))));
            foreach (var row in rows) yield return row;
        }
    }

    internal IEnumerable<LogEvent> Timeline(CancellationToken token = default)
    {
        var events = Stations.SelectMany(s => Events(s,token)).OrderBy(e => e.Utc)
            .ThenBy(e => e.Run).ThenBy(e => e.Sequence);
        foreach (var row in events)
        {
            token.ThrowIfCancellationRequested();
            yield return row;
        }
    }

    internal MeasurementSeries Load(DataSeries series, CancellationToken token = default)
    {
        Require(Stations.Any(s => s.Series.Any(v => ReferenceEquals(v, series))));
        var values = new double[series.Count];
        var times = series.ExplicitTimes ? new double[series.Count] : null;
        int i = 0;
        foreach (var part in series.Blocks)
        {
            token.ThrowIfCancellationRequested();
            var data = Verified(part);
            for (int offset = 0; offset < data.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                values[i] = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(offset));
                Require(double.IsFinite(values[i]));
                offset += 8;
                if (times == null) continue;
                times[i] = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(offset));
                Require(double.IsFinite(times[i]) && (i == 0 ? times[i] == series.Start : times[i] > times[i-1]));
                offset += 8;
            }
        }
        return new(series.Key, series.Title, series.Unit, values, limits: series.Limits,
            verdicts: series.Verdicts.Length == 0 ? null : series.Verdicts, rule:series.Rule,
            start:series.Start, periodMs:series.PeriodMs, times:times, token:token);
    }

    internal void Verify(CancellationToken token)
    {
        foreach (var station in Stations)
        {
            for (int i=0;i<station.PublicPages.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                Values(station,i);
            }
            foreach (var series in station.Series) Load(series, token);
            foreach (var _ in Events(station, token)) { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _zip.Dispose();
            _file.Dispose();
        }
    }
}
