using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Remote;

// Compact wire records only. Never send engine objects, local diagnostics, user
// paths, DUT identifiers, wiring maps or source code as event/status payloads.
internal sealed record Target(Guid RunnerId, Guid BootId, Guid ListenerId);
internal sealed record Hello(int Major = 1, int Minor = 0, bool DynamicStations = true, string Name = "Studio");
internal sealed record Welcome(Target Target, int Major, int Minor, string Mode, string OS, string Architecture,
    bool DynamicStations, string[] Formats, string[] Controls, int MaximumBytes, int FrameLimit, Snapshot Snapshot);
internal sealed record ReleaseInfo(string PackageId, string Name, int Version, string Digest, string Format);
internal sealed record Library(long Revision, string? StationProfileHash, ReleaseInfo? Effective, string Source,
    ReleaseInfo? Current, ReleaseInfo? Previous, ReleaseInfo[] Candidates, int? Next);
internal sealed record Page(int Offset = 0, int Count = 24);
internal sealed record PackageQuery(string PackageId);
internal sealed record StationPlanInfo(string PackageId, long Revision, string? StationProfileHash, string? Mode,
    int MaxParallel, string[] StationIds, string[] ScanOrder, string[] DebugStations,
    string? RunRestriction, string? DebugRestriction);
internal sealed record StationState(string StationId, string Phase, Guid? JobId, Guid? BatchId,
    Guid? StationRunId, bool ReceiptPending, string? Verdict);
internal sealed record Snapshot(long Revision, string? StationProfileHash, string Plan, string? Mode, int MaxParallel,
    string[] StationIds, string[] ScanOrder, StationState[] Stations, ReleaseInfo? Effective,
    bool AllowActivate, bool AllowHistory, string? Controller, bool CanAcquire, string? BlockedBy,
    DebugState? Debug, long ThroughSeq, long Policy);
internal sealed record Upload(string PackageId, int Length, string Format);
internal sealed record Ticket(Guid TransferId, string ObjectId, string Direction, int Length);
internal sealed record UploadReady(Ticket? Ticket, ReleaseInfo? Present);
internal sealed record Commit(Guid UploadId);
internal sealed record Acquire(long ExpectedRevision, string? ExpectedStationProfileHash);
internal sealed record Lease(long LeaseEpoch, Guid RecoveryId, long Revision);
internal sealed record Control(long LeaseEpoch);
internal sealed record Activation(long LeaseEpoch, long ExpectedRevision, string? ExpectedStationProfileHash,
    string PackageId, string? ExpectedEffective, string? ExpectedCurrent, string? ExpectedPrevious = null);
internal sealed record ActivationResult(long Revision, ReleaseInfo Current, ReleaseInfo? Previous);
internal sealed record StatusQuery(Guid OriginalRequestId, Guid RecoveryId);
internal sealed record Operation(string State, Guid? DebugId = null, Guid? BatchId = null, string? PackageId = null);
internal sealed record Reattach(Guid OriginalRequestId, Guid DebugId, Guid RecoveryId);
internal sealed record StopPoint(string Node, int Comparison, double Threshold);
internal sealed record DebugPlan(long LeaseEpoch, long ExpectedRevision, string? ExpectedStationProfileHash,
    string PackageId, string StationId, StopPoint[] Breakpoints, string[] Watches, bool PauseAtEntry = false);
internal sealed record DebugSettings(StopPoint[] Breakpoints, string[] Watches);
internal sealed record DebugAction(long LeaseEpoch, Guid DebugId, Guid? PauseId = null,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DebugSettings? Settings = null);
internal sealed record PauseLocation(string[] Parents, string Reason);
internal sealed record PauseInfo(Guid PauseId, string Node, Guid InvocationId, double Input, Dictionary<string, double> Watches,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PauseLocation? Location = null);
internal sealed record DebugState(Guid DebugId, Guid BatchId, Guid? StationRunId, string PackageId,
    string StationId, string Phase, PauseInfo? Pause, bool Lost, string? Verdict, bool TemplateFailed);
internal sealed record Subscribe(string? Station = null, long? After = null, long? Policy = null);
internal sealed record Subscription(Guid SubscriptionId, Snapshot Snapshot, Sample[] Recent, bool Gap);
internal sealed record Feed(Guid SubscriptionId, Snapshot Snapshot, Sample[] Events, bool Gap);
internal sealed record Sample(long Seq, Guid BatchId, Guid StationRunId, Guid InvocationId,
    string StationId, string Node, double Value, string Unit, string Verdict, DateTimeOffset Received, double ElapsedMs);
internal sealed record RunQuery(Guid BatchId, Guid StationRunId, int Offset = 0);
internal sealed record RunSummary(Guid BatchId, Guid StationRunId, string StationId, string Purpose,
    string PackageId, string State, string Verdict, bool Integrity, bool Report, DateTimeOffset Started);
internal sealed record StepReading(string Id, Guid InvocationId, double? Value, string? Unit, string Verdict);
internal sealed record WaveInfo(Guid Id, int Samples, double Period, string Unit);
internal sealed record RunDetail(RunSummary Summary, StepReading[] Steps, int? Next, WaveInfo[] Waves);
internal sealed record ArtifactQuery(Guid BatchId, Guid StationRunId, Guid Id);
internal sealed record History(RunSummary[] Items, int? Next, int Processing, int Unavailable);
internal sealed record Empty;

internal sealed record Command(string Method, Guid RequestId, Target? Target, JsonElement Data);
internal sealed record Reply(Guid RequestId, string? Error, JsonElement Data);
internal sealed class RemoteError(string code) : IOException(code)
{
    internal string Code { get; } = code;
}
