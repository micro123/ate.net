using System.Security.Cryptography;
using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate.Runner;

internal sealed record RecoveredRun(RunTicket Ticket, TestRunResult[] Results, bool Reviewed, RecoveredViews? Views);

// Project each station while its verified archive is open. Only publish the
// projected data after the whole ticket has passed the recovery checks.
internal sealed class RecoveredViews
{
    internal Dictionary<string, MeasurementSeries[]> Readings { get; } = [];
    private readonly List<VisualOutputs> _pages = [];
    internal OutputFrame? Frame => _pages.Count == 0 ? null : VisualOutputs.Frame(_pages);
    internal string Error { get; private set; } = "";

    internal void Read(ArchivedRun record)
    {
        try
        {
            Readings.Add(record.Run.StationId, MeasurementBook.Read(record));
            if (record.Snapshot is { Display.Pages.Length: > 0 } or { Schema: 2 })
                _pages.Add(VisualOutputs.Read(record));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A partial run can be signed off, but cannot be replayed as complete.
            Error += $"{record.Run.StationId} 归档无法完整回放，请复核运行记录。 ";
        }
    }
}

internal sealed partial class RunnerLedger
{
    internal bool HasPending => Directory.Exists(Pending) && Directory.EnumerateFiles(Pending, "*.json").Any();

    internal async Task Recover(RunnerBench bench, bool restoreViews = false)
    {
        await RecoverDebug().ConfigureAwait(false);
        if (!HasPending) return;
        var records = new List<RecoveredRun>();
        var occupied = new HashSet<string>();
        RunPackage? package = null;
        byte[]? bytes = null;
        foreach (string file in Directory.GetFiles(Pending, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id))
                throw new InvalidDataException("待复核记录的批次号无效。");
            try
            {
                var ticket = Durable.Read<RunTicket>(file);
                var identity = ticket.Identity;
                if (identity.Batch != id || ticket.RunnerId != instance.Id || ticket.JobId == Guid.Empty ||
                    identity.PackageId is not { Length: 64 } || !identity.PackageId.All(char.IsAsciiHexDigit))
                    throw new InvalidDataException("未决记录与当前实例不符。");
                using var gate = RunnerPaths.BatchLock(instance.State, id);
                bool reserved = ticket.Unique && ticket.Operation.IsReserved(instance.Storage);
                if (!ticket.Accepted && !reserved && !Directory.Exists(DirectoryFor(id)) && ticket.Runs == null &&
                    !File.Exists(RunnerPaths.Writing(instance.State, id)))
                {
                    File.Delete(file);
                    continue;
                }
                if (!ticket.Accepted || ticket.Unique != reserved)
                    throw new InvalidDataException("占号或接纳状态不明。");
                var original = package ?? RunPackage.Open(Snapshot(identity.PackageId), out bytes)
                    .WithStations(ticket.Wiring == null ? null : StationProfile.Decode(ticket.Wiring));
                if (ticket.Wiring != null && Convert.ToHexString(SHA256.HashData(ticket.Wiring)) != identity.StationProfileHash ||
                    ticket.Wiring == null && identity.StationProfileHash != null)
                    throw new InvalidDataException("准入工位配置丢失或已更改。");
                ticket.Check(original);
                var views = restoreViews ? new RecoveredViews() : null;
                var results = await Verify(ticket, ticket.Runs, views == null ? null : views.Read).ConfigureAwait(false);
                bool reviewed = Reviewed(ticket);
                if (identity.Stations.Any(s => !occupied.Add(s.Id)))
                    throw new InvalidDataException("同一工位存在多条未交接批次。");
                if (ticket.Runs == null)
                {
                    ticket = ticket with { Runs = results.Select(r => r.StationRunId).ToArray() };
                    Durable.Write(file, ticket, replace:true);
                }
                File.Delete(RunnerPaths.Writing(instance.State, id));
                package = original;
                records.Add(new(ticket, results, reviewed, views));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Hold(id, e.Message);
            }
        }
        if (package != null) bench.Restore(package, bytes!, records);
    }

    internal void MarkInterrupted(Guid batch, string reason)
    {
        if (!_holds.TryGetValue(batch, out var cause) || string.IsNullOrWhiteSpace(reason) || reason.Length > 256 ||
            reason.Any(char.IsControl))
            throw new InvalidOperationException("仅可对未决批次登记中断，请提供处理理由。");
        var pending = File.Exists(DebugFile(batch)) ? DebugFile(batch) : FileFor(batch);
        string destination = Path.Combine(instance.State, "interrupted", batch.ToString("N"));
        Directory.CreateDirectory(destination);
        Durable.Write(Path.Combine(destination, "resolution.json"), new
        {
            Instance = instance.Id, Batch = batch, Reason = reason, Cause = cause, At = DateTimeOffset.UtcNow
        }, replace:true);
        if (File.Exists(pending)) File.Move(pending, Path.Combine(destination, "original.json"));
        // Retain the marker on unresolved data. It cannot become valid history.
        // The host must be restarted after an explicit local disposition.
        Hold(batch, "已登记中断，请重启本机宿主后复核。");
    }
}
