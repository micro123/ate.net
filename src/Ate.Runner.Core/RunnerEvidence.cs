using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate.Runner;

internal sealed record ExecutionIdentity(Guid Batch, string PackageId, string Project, int Version, string Digest,
    string? StationProfileHash, TestRunPurpose Purpose, StationInput[] Stations)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OmittedItems { get; init; }

    internal static ExecutionIdentity For(Guid batch, RunPackage package, TestRunPurpose purpose, StationInput[] stations) =>
        new(batch, package.PackageId, package.Name, package.Version, package.Digest, package.Stations.Digest, purpose, stations);

    // Do not infer the expected profile from the run being verified. A missing
    // profile field in a wired run must not turn it into a legacy default run.
    internal void Check(ArchivedRun record)
    {
        var run = record.Run;
        var input = Stations.SingleOrDefault(s => s.Id == run.StationId);
        if (input == null || run.DutId != input.Serial || run.CampaignId != Batch ||
            run.Simulation != (Purpose != TestRunPurpose.Diagnostic) ||
            run.Inputs.ContainsKey("localInstruments") != (Purpose == TestRunPurpose.Diagnostic) ||
            run.Inputs.GetValueOrDefault("omittedItems")?.Text != OmittedItems ||
            OmittedItems != null && run.Verdict == TestVerdict.Pass ||
            run.Purpose != Purpose || run.PlanVersion != Version ||
            (Purpose == TestRunPurpose.LiveDebug || record.Snapshot?.DeviceRoles != null) &&
                run.Inputs.GetValueOrDefault("packageId")?.Text != PackageId ||
            run.Inputs.GetValueOrDefault("sourceHash")?.Text != Digest ||
            run.Inputs.GetValueOrDefault("project")?.Text != Project ||
            run.Inputs.ContainsKey("stationProfileHash") != (StationProfileHash != null) ||
            run.Inputs.GetValueOrDefault("stationProfileHash")?.Text != StationProfileHash)
            throw new InvalidDataException("运行来源、用途、工位或接线与准入记录不符。");
        if (run.State is not (TestRunState.Completed or TestRunState.Cancelled or TestRunState.Error or TestRunState.TimedOut) ||
            run.CleanupDurability?.Any(c => c.UndurableCleanup) == true ||
            run.Callbacks?.Any(c => !c.Returned || c.ErrorCode != null) == true)
            throw new InvalidDataException("运行终态或资源清理未确认。");
        if (!record.ReportVerified || !record.FilesVerified || run.State == TestRunState.Completed && !record.IntegrityVerified)
            throw new InvalidDataException($"必需报告或过程证据未通过核验。{run.StationId} {run.State} 报告 {record.ReportVerified} {record.Evidence}");
    }

    internal async Task<TestRunResult[]> VerifyLocked(string storage, Guid[]? expectedRuns,
        Action<ArchivedRun>? onVerified = null)
    {
        var archive = new RunArchive(storage);
        var results = new Dictionary<string, TestRunResult>();
        await foreach (var record in archive.ReadBatchLocked(Batch, Stations.Length, expectedRuns).ConfigureAwait(false))
        {
            Check(record);
            results.Add(record.Run.StationId, record.Run);
            onVerified?.Invoke(record);
        }
        return Stations.Select(s => results[s.Id]).ToArray();
    }
}

internal sealed record RunTicket(Guid RunnerId, Guid JobId, ExecutionIdentity Identity, OperatorAdmission Operation,
    byte[]? Wiring, bool Unique, bool Review, bool Accepted = false, Guid[]? Runs = null, bool TemplateFailed = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, Guid>? Submitted { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequiresRegistration { get; init; }

    internal string? SubmissionError()
    {
        if (Submitted == null) return RequiresRegistration ? "接纳后缺失工位登记，须本机复核。" : null;
        var missing = Identity.Stations.Where(s => !Submitted.ContainsKey(s.Id)).Select(s => s.Id).ToArray();
        if (missing.Length > 0) return $"接纳后中断，工位 {string.Join("、", missing)} 未登记运行号，须本机复核。";
        if (Submitted.Count != Identity.Stations.Length || Submitted.Values.Contains(Guid.Empty) ||
            Submitted.Values.Distinct().Count() != Submitted.Count) return "工位运行号存在冲突，须本机复核。";
        return null;
    }

    internal void Check(RunPackage package)
    {
        if (Identity.PackageId != package.PackageId || Identity.Digest != package.Digest ||
            Identity.Project != package.Name || Identity.Version != package.Version ||
            Identity.Purpose is not (TestRunPurpose.Simulation or TestRunPurpose.Diagnostic) ||
            Identity.Purpose == TestRunPurpose.Diagnostic && (package.Visual?.DeviceRoles == null || Identity.Stations.Length != 1) ||
            Identity.StationProfileHash != package.Stations.Digest ||
            Operation.Batch != Identity.Batch || Operation.Digest != package.Digest || Operation.Project != package.Name ||
            Operation.Version != package.Version || !Operation.Stations.SequenceEqual(Identity.Stations) ||
            !Operation.Confirmed.SequenceEqual(package.Operation.Checks) ||
            Unique != package.Operation.Unique || Review != package.Operation.Review ||
            (RequiresRegistration || package.Visual?.DeviceRoles != null) != (Submitted != null))
            throw new InvalidDataException("批次身份或操作策略冲突。");
        package.ValidateInputs(Identity.Stations);
    }
}

internal sealed record ReviewReceipt(DateTimeOffset Reviewed, Guid BatchId, string PackageId,
    string? StationProfileHash, string Package, StationInput[] Stations)
{
    internal static ReviewReceipt For(ExecutionIdentity identity) => new(DateTimeOffset.UtcNow, identity.Batch,
        identity.PackageId, identity.StationProfileHash, identity.Digest, identity.Stations);

    internal bool Matches(ExecutionIdentity identity) => BatchId == identity.Batch && PackageId == identity.PackageId &&
        StationProfileHash == identity.StationProfileHash && Package == identity.Digest && Stations.SequenceEqual(identity.Stations);
}
