using SimpleSharp.TestEngine;

namespace Ate;

public sealed record RunKey(Guid Batch, Guid Run);
public sealed record PlanIdentity(string Project, int Version, string Digest)
{
    public static PlanIdentity Of(TestRunResult run) => new(run.Inputs.GetValueOrDefault("project")?.Text ?? run.PlanId,
        run.PlanVersion, run.Inputs.GetValueOrDefault("sourceHash")?.Text ?? run.PlanHash);
}

public sealed record RunSummary(RunKey Key, string Serial, string Station, DateTimeOffset Start, TestRunPurpose Purpose,
    TestRunState State, TestVerdict Verdict, bool Complete, bool Simulation, Guid? RetestGroup, PlanIdentity? Plan = null)
{
    internal string? Coverage { get; init; }
}
public sealed record RunIndex(RunSummary[] Rows, int Unavailable)
{
    public int Processing { get; init; }
}
public sealed record ArchivedRun(TestRunResult Run, Trace? Trace, string Evidence, string[] Events, bool ReportVerified)
{
    public Trace[] Traces { get; init; } = [];
    internal Visual.PanelImage[] PanelImages { get; init; } = [];
    public bool IntegrityVerified { get; init; }
    // Cancellation may leave a verified partial archive. It is still unsuitable
    // for complete-evidence replay.
    internal bool FilesVerified { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<TestRunEvent> Journal { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public Visual.VisualProject? Snapshot { get; init; }
}

public sealed class RunArchive(string storage)
{
    internal string BatchDirectory(Guid batch) => Path.Combine(storage, batch.ToString("N"));

    internal async Task<TestRunResult[]> ListLocked(Guid batch)
    {
        await using var data = Open(batch);
        return TestHistory.RunIds(data).Select(id => TestHistory.Open(data, id)).ToArray();
    }

    private string Data(Guid batch) => Path.Combine(storage, batch.ToString("N"), "data");

    private TestDataStore Open(Guid batch)
    {
        string path = Data(batch);
        if (!File.Exists(Path.Combine(path, "store.id"))) throw new IOException("找不到批次记录。");
        return new TestDataStore(path);
    }

    // Only managed Runner directories have this sidecar. Legacy/Studio archives
    // remain readable in place without creating any new files next to them.
    internal IDisposable? Enter(Guid batch)
    {
        string state = RunnerPaths.State(storage);
        if (!Directory.Exists(state)) return null;
        var gate = RunnerPaths.BatchLock(state, batch);
        if (!File.Exists(RunnerPaths.Writing(state, batch))) return gate;
        gate.Dispose();
        throw new BatchBusyException();
    }

    // The caller holds the batch lock. Keep a single, consistent index open
    // and release each station's waveforms before reading the next station.
    internal async IAsyncEnumerable<ArchivedRun> ReadBatchLocked(Guid batch, int stations, Guid[]? expected, bool portable = false)
    {
        await using var data = Open(batch);
        var ids = TestHistory.RunIds(data).ToArray();
        if (ids.Length != stations || expected != null && !ids.Order().SequenceEqual(expected.Order()))
            throw new InvalidDataException("批次的工位运行号不完整或冲突。");
        foreach (var id in ids)
            yield return await ReadStation(data, new(batch, id), portable).ConfigureAwait(false);
    }

    public async Task<RunIndex> SearchAsync(string filter, DateTimeOffset? from = null, DateTimeOffset? until = null)
    {
        var rows = new List<RunSummary>();
        int unavailable = 0, processing = 0;
        if (!Directory.Exists(storage)) return new([], 0);
        foreach (string directory in Directory.EnumerateDirectories(storage))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var batch)) continue;
            try
            {
                using var gate = Enter(batch);
                await using var data = Open(batch);
                foreach (Guid id in TestHistory.RunIds(data))
                {
                    var run = TestHistory.Open(data, id);
                    var key = new RunKey(batch, id);
                    if (run.StartedAt < from || run.StartedAt >= until) continue;
                    var coverage = run.Inputs.GetValueOrDefault("coverage")?.Text;
                    string haystack = $"{run.Inputs.GetValueOrDefault("project")?.Text} v{run.PlanVersion} {run.DutId} {batch:N} {batch:D} {run.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm} {run.StationId} " +
                        (run.Simulation ? "仿真" : "实测") + (coverage == null ? "" : " 部分 " + coverage);
                    if (!haystack.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    rows.Add(new(key, run.DutId, run.StationId, run.StartedAt, run.Purpose, run.State, run.Verdict,
                        run.EvidenceComplete, run.Simulation, run.RetestGroupId, PlanIdentity.Of(run)) { Coverage = coverage });
                }
            }
            catch (BatchBusyException) { processing++; }
            catch (Exception error) when (error is not OutOfMemoryException) { unavailable++; }
        }
        return new(rows.OrderByDescending(row => row.Start).ThenBy(row => row.Key.Run).ToArray(), unavailable) { Processing = processing };
    }

    public async Task<ArchivedRun> ReadAsync(RunKey key)
    {
        using var gate = Enter(key.Batch);
        return await ReadLockedAsync(key).ConfigureAwait(false);
    }

    internal async Task<ArchivedRun> ReadLockedAsync(RunKey key)
    {
        await using var data = Open(key.Batch);
        if (!TestHistory.RunIds(data).Contains(key.Run)) throw new InvalidDataException("记录已移除。");
        return await ReadStation(data, key).ConfigureAwait(false);
    }

    private async Task<ArchivedRun> ReadStation(TestDataStore data, RunKey key, bool portable = false)
    {
        var jobs = new TestReportService(data).Jobs(key.Run);
        bool verified = jobs.Any(TestReports.VerifyDelivery);
        if (!verified && jobs.Any(job => job.State == "Completed"))
        {
            // A fresh file may briefly be open exclusively. Recheck the original receipt
            // once before opening the result. Missing/changed bytes still fail both checks.
            await Task.Delay(50).ConfigureAwait(false);
            verified = jobs.Any(TestReports.VerifyDelivery);
        }
        var run = TestHistory.Open(data, key.Run);
        var files = data.Manifest(key.Run).Artifacts;
        var problems = new List<string>();
        foreach (var file in files)
        {
            try { using var checkedFile = data.OpenArtifact(file.ArtifactId); }
            catch (Exception error) when (error is not OutOfMemoryException) { problems.Add(file.Descriptor.Name); }
        }
        Visual.VisualProject? source = null;
        try { source = Scripts.ScriptBench.VerifySource(Path.Combine(storage, key.Batch.ToString("N")), run); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            problems.Add(run.PlanId == "script-bench" ? "脚本快照" : "工程快照");
        }
        Trace[] traces = [];
        try { traces = RunData.ReadTraces(data, run, source).ToArray(); }
        catch (Exception error) when (error is not OutOfMemoryException) { problems.Add("原始波形"); }
        Visual.PanelImage[] panelImages = [];
        if (source?.HasPanel == true)
        {
            try { panelImages = Visual.PanelImage.Read(data, run, source); }
            catch (Exception error) when (error is not OutOfMemoryException) { problems.Add("面板调用或截图"); }
        }
        string evidence = problems.Count > 0 ? "缺失或损坏  " + string.Join("、", problems.Distinct())
            : $"附件 {files.Count} 件    证据{(run.EvidenceComplete ? "完整" : "待复核")}";
        IReadOnlyList<TestRunEvent> journal = portable ? [] : data.ReadEvents(key.Run);
        var events = journal.Select(e =>
            $"#{e.Sequence}   {e.Utc.ToLocalTime():HH:mm:ss.fff}   {e.Kind}   {e.Invocation?.StepPath}   {e.Message}").ToArray();
        return new(run, traces.FirstOrDefault(), evidence, events, verified)
        {
            Journal = journal, Traces = traces, PanelImages = panelImages, Snapshot = source, FilesVerified = problems.Count == 0,
            IntegrityVerified = problems.Count == 0 && run.EvidenceComplete
        };
    }
}
