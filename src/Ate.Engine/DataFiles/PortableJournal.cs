using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using SimpleSharp.TestEngine;
using static Ate.DataFiles.DataContainer;

namespace Ate.DataFiles;

internal enum Severity { Unknown, Debug, Info, Warning, Error, Critical }
internal enum Coverage { Unproven, Sealed, Missing, Damaged }
internal sealed record JournalSeal(Guid Run, int Count, long Bytes, string Digest);
internal sealed record LogEvent(Guid Run, long Sequence, DateTimeOffset Utc, long Tick, string Kind,
    Guid? Invocation, Severity Level, TestStepState? State, TestVerdict? Verdict)
{
    public bool Abnormal => Level >= Severity.Warning || Verdict is TestVerdict.Fail or TestVerdict.Indeterminate;
    internal int Priority => Kind is "RunAccepted" or "RunRetired" ? 0 :
        Level == Severity.Critical ? 1 : Level == Severity.Error ? 2 :
        Verdict is TestVerdict.Fail or TestVerdict.Indeterminate ? 3 : Level == Severity.Warning ? 4 : 6;
}
internal sealed record LogPage(Part Block, int Count, long First, long Last, DateTimeOffset Min, DateTimeOffset Max);
internal sealed record JournalIndex(Coverage Source, int? Total, int Read, int Kept, int MissingAlerts,
    bool ClockReversed, int[] Counts, int[] Retained, LogPage[] Pages)
{
    public bool Complete => Source == Coverage.Sealed && Read == Kept;
}

internal static class PortableJournal
{
    internal static (int Rows, int Bytes) Budget(int runs)
    {
        Require(runs is >= 1 and <= 256);
        return (Math.Min(16384, 262144 / runs), Math.Min(8 << 20, (128 << 20) / runs));
    }

    // Project only stable event codes. Messages, payloads and diagnostic text
    // may contain addresses, paths or private values and never cross this boundary.
    private static LogEvent Project(JsonElement row, TestRunResult run, Dictionary<Guid, TestStepResult> steps, int position)
    {
        Require(row.GetProperty("StationRunId").GetGuid() == run.StationRunId &&
            row.GetProperty("Sequence").GetInt64() == position);
        var kind = row.GetProperty("Kind").GetString();
        kind = kind switch
        {
            "RunAccepted" or "RunRetired" or "ActionIntent" or "ActionRetired" or "CleanupRegistered" or
            "CleanupIntent" or "CleanupRetired" or "Diagnostic" or "CleanupDiagnostic" or "CohortBarrier" or
            "CohortPrepared" or "CohortReleased" => kind,
            _ => "Other"
        };
        TestStepResult? step = null;
        Guid? invocation = null;
        if (row.GetProperty("Invocation") is { ValueKind: JsonValueKind.Object } obj)
        {
            var id = obj.GetProperty("InvocationId").GetGuid();
            Require(obj.GetProperty("StationRunId").GetGuid() == run.StationRunId);
            if (steps.TryGetValue(id, out var matched))
            {
                Require(matched.Invocation.Attempt == obj.GetProperty("Attempt").GetInt32() &&
                    matched.Invocation.StepPath == obj.GetProperty("StepPath").GetString());
                invocation = id;
                if (kind is "ActionRetired" or "CleanupRetired") step = matched;
            }
        }
        var level = step?.State switch
        {
            TestStepState.TimedOut or TestStepState.Error => kind == "CleanupRetired" ? Severity.Critical : Severity.Error,
            TestStepState.Cancelled => Severity.Warning,
            _ when kind is "Diagnostic" or "CleanupDiagnostic" or "Other" => Severity.Unknown,
            _ => Severity.Info
        };
        return new(run.StationRunId, position, row.GetProperty("Utc").GetDateTimeOffset(),
            row.GetProperty("MonotonicTimestamp").GetInt64(), kind, invocation, level, step?.State, step?.Verdict);
    }

    internal static JournalIndex WriteLog(ZipArchive zip, string folder, TestRunResult run, int runs,
        bool initial, CancellationToken token)
    {
        var events = new List<LogEvent>();
        var id = run.StationRunId;
        string path = Path.Combine(folder, "data", "journals", $"{id:N}.jsonl");
        string sealPath = Path.Combine(folder, $"{id:N}.events.json");
        var source = Coverage.Unproven;
        JournalSeal? seal = null;
        try
        {
            if (File.Exists(sealPath))
            {
                Require(new FileInfo(sealPath).Length <= 4096);
                seal = Decode<JournalSeal>(File.ReadAllBytes(sealPath));
                Require(seal.Run == id && seal.Count is >= 0 and <= 262144);
            }
            if (!File.Exists(path)) source = Coverage.Missing;
            else
            {
                var steps = run.Steps.ToDictionary(s => s.Invocation.InvocationId);
                using var file = File.OpenRead(path);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] line = new byte[65536], buffer = new byte[65536];
                int used = 0;
                Require(file.Length <= 1L << 30);
                for (int n; (n = file.Read(buffer)) > 0;)
                {
                    token.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, n);
                    for (int i = 0; i < n; i++)
                    {
                        if (buffer[i] != 10)
                        {
                            Require(used < line.Length);
                            line[used++] = buffer[i];
                            continue;
                        }
                        Require(events.Count < 262144);
                        using var row = JsonDocument.Parse(line.AsMemory(0, used), new() { AllowDuplicateProperties = false });
                        events.Add(Project(row.RootElement, run, steps, events.Count + 1));
                        used = 0;
                    }
                }
                Require(used == 0);
                var actual = new JournalSeal(id, events.Count, file.Length, Convert.ToHexString(hash.GetHashAndReset()));
                if (initial && seal == null && events.FirstOrDefault()?.Kind == "RunAccepted" &&
                    events.LastOrDefault()?.Kind == "RunRetired")
                {
                    using var output = new FileStream(sealPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    JsonSerializer.Serialize(output, actual, Json);
                    output.Flush(true);
                    seal = actual;
                }
                if (seal != null) source = seal == actual ? Coverage.Sealed : Coverage.Damaged;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or InvalidOperationException
            or KeyNotFoundException or FormatException or UnauthorizedAccessException) { source = Coverage.Damaged; }

        var (rows, bytes) = Budget(runs);
        bytes -= 4096;
        var chosen = new SortedDictionary<int, LogEvent>();
        var context = new HashSet<int>();
        var calls = new HashSet<Guid>();
        void Keep(int i)
        {
            if (chosen.Count >= rows || bytes < 128 || chosen.ContainsKey(i)) return;
            var item = events[i];
            int cost = JsonSerializer.SerializeToUtf8Bytes(item, Json).Length + 128;
            Require(cost <= 4224);
            if (cost > bytes) return;
            bytes -= cost;
            chosen.Add(i, item);
            if (!item.Abnormal) return;
            if (item.Invocation is { } invocation) calls.Add(invocation);
            for (int j = i - 2; j <= i + 2; j++) context.Add(j);
        }
        for (int p = 0; p <= 4; p++)
        {
            int first = events.FindIndex(e => e.Priority == p);
            if (first < 0) continue;
            Keep(first);
            Keep(events.FindLastIndex(e => e.Priority == p));
            for (int i = first + 1; i < events.Count; i++)
                if (events[i].Priority == p) Keep(i);
        }
        for (int i = 0; i < events.Count; i++)
            if (context.Contains(i) || events[i].Invocation is { } call && calls.Contains(call)) Keep(i);
        foreach (var level in new[] { Severity.Info, Severity.Unknown, Severity.Debug })
            for (int i = 0; i < events.Count; i++) if (events[i].Level == level) Keep(i);

        var pages = new List<LogPage>();
        foreach (var group in chosen.Values.Chunk(256))
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(group, Json);
            Require(data.Length <= 128 << 10);
            var block = Write(zip, $"{id:N}/log/{pages.Count}", data);
            pages.Add(new(block, group.Length, group[0].Sequence, group[^1].Sequence, group.Min(e => e.Utc), group.Max(e => e.Utc)));
        }
        int[] Counts(IEnumerable<LogEvent> items) => Enum.GetValues<Severity>().Select(l => items.Count(e => e.Level == l)).ToArray();
        var result = new JournalIndex(source, seal?.Count, events.Count, chosen.Count,
            events.Count(e => e.Abnormal) - chosen.Values.Count(e => e.Abnormal),
            events.Zip(events.Skip(1)).Any(p => p.First.Utc > p.Second.Utc),
            Counts(events), Counts(chosen.Values), [..pages]);
        Require(JsonSerializer.SerializeToUtf8Bytes(result, Json).Length + pages.Sum(p => p.Block.Bytes) <= Budget(runs).Bytes);
        return result;
    }
}
