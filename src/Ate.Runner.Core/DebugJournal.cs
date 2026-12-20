using System.Security.Cryptography;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Runner;

internal sealed record DebugTicket(Guid RunnerId, Guid RequestId, Guid DebugId, ExecutionIdentity Identity,
    byte[]? Wiring, Guid? StationRunId = null, string Phase = "starting", bool TemplateFailed = false);

internal sealed partial class RunnerLedger
{
    private string DebugPending => Path.Combine(instance.State, "debug-pending");
    private string DebugFile(Guid id) => Path.Combine(DebugPending, id.ToString("N") + ".json");
    private string DebugArchive(Guid id) => Path.Combine(instance.State, "debug-completed", id.ToString("N") + ".json");

    internal DebugTicket AcceptDebug(Guid requestId, RunPackage package, string station)
    {
        if (Blocked || HasPending) throw new InvalidOperationException("存在未决批次。");
        using var capacity = DataFiles.StorageBudget.Original(instance.Storage, 1, default);
        var debugId = Guid.NewGuid();
        string serial = package.Operation.Prefix + "DEBUG-" + debugId.ToString("N")[..16];
        var identity = ExecutionIdentity.For(Guid.NewGuid(), package, TestRunPurpose.LiveDebug, [new(station, serial)]);
        var ticket = new DebugTicket(instance.Id, requestId, debugId, identity, package.Stations.Profile?.Encode());
        Durable.Write(DebugFile(identity.Batch), ticket);
        return ticket;
    }

    internal async Task<BatchResult> Debug(DebugTicket ticket, RunPackage package,
        Func<NodeEvent, CancellationToken, Task> observe, Action<Guid> submitted, Action verifying, CancellationToken token)
    {
        var identity = ticket.Identity;
        var id = identity.Batch;
        try
        {
            using var capacity = DataFiles.StorageBudget.Original(instance.Storage, 1, token);
            using var gate = RunnerPaths.BatchLock(instance.State, id);
            Durable.Write(RunnerPaths.Writing(instance.State, id), ticket.DebugId);
            package.Stations.Submitted = (_, run) =>
            {
                ticket = ticket with { StationRunId = run, Phase = "running" };
                Durable.Write(DebugFile(id), ticket, replace:true);
                submitted(run);
            };
            var result = await package.DebugAsync(instance.Storage, identity.Stations.Single(),
                new(id, ticket.DebugId, identity.PackageId), observe, token).ConfigureAwait(false);
            verifying();
            ticket = ticket with { Phase = "archiving", TemplateFailed = result.TemplateFailed };
            Durable.Write(DebugFile(id), ticket, replace:true);
            await FinishDebug(ticket).ConfigureAwait(false);
            return await DataFiles.DataExport.Finish(Task.FromResult(result), locked:true).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            if (token.IsCancellationRequested && ticket.StationRunId == null)
            {
                // An explicit stop before submission has no run and no verdict.
                ArchiveDebug(ticket with { Phase = "cancelled" });
            }
            else Hold(id, e.Message);
            throw;
        }
    }

    private void ArchiveDebug(DebugTicket ticket)
    {
        var batch = ticket.Identity.Batch;
        Durable.Write(DebugFile(batch), ticket, replace:true);
        Directory.CreateDirectory(Path.GetDirectoryName(DebugArchive(batch))!);
        // Clear the processing marker while the batch lock is held and the
        // pending ticket is still recoverable if this process stops.
        File.Delete(RunnerPaths.Writing(instance.State, batch));
        File.Move(DebugFile(batch), DebugArchive(batch));
    }

    private async Task FinishDebug(DebugTicket ticket)
    {
        var identity = ticket.Identity;
        if (ticket.RunnerId != instance.Id || ticket.DebugId == Guid.Empty || identity.Purpose != TestRunPurpose.LiveDebug ||
            identity.Stations.Length != 1 || ticket.RequestId == Guid.Empty ||
            identity.StationProfileHash != (ticket.Wiring == null ? null : Convert.ToHexString(SHA256.HashData(ticket.Wiring))))
            throw new InvalidDataException("调试身份或台架快照不符。");
        var results = await identity.VerifyLocked(instance.Storage, ticket.StationRunId == null
            ? null : [ticket.StationRunId.Value]).ConfigureAwait(false);
        var result = results.Single();
        if (result.Inputs.GetValueOrDefault("packageId")?.Text != identity.PackageId ||
            result.Inputs.GetValueOrDefault("debugId")?.Text != ticket.DebugId.ToString("N"))
            throw new InvalidDataException("原运行包或调试号不符。");
        ArchiveDebug(ticket with { StationRunId = result.StationRunId, Phase = result.State.ToString() });
    }

    private async Task RecoverDebug()
    {
        if (!Directory.Exists(DebugPending)) return;
        foreach (var file in Directory.GetFiles(DebugPending, "*.json"))
        {
            var id = Guid.ParseExact(Path.GetFileNameWithoutExtension(file), "N");
            try
            {
                var ticket = Durable.Read<DebugTicket>(file);
                if (ticket.Identity.Batch != id) throw new InvalidDataException("批次身份冲突。");
                using var gate = RunnerPaths.BatchLock(instance.State, id);
                await FinishDebug(ticket).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Hold(id, "调试中断，待复核。 " + e.Message);
            }
        }
    }

    internal ExecutionIdentity Identity(Guid id, Guid run)
    {
        if (File.Exists(DebugArchive(id)))
        {
            var debug = Durable.Read<DebugTicket>(DebugArchive(id));
            if (debug.StationRunId == run && debug.RunnerId == instance.Id && debug.Identity.Batch == id)
                return debug.Identity;
        }
        else
        {
            var file = FileFor(id);
            if (!File.Exists(file)) file = Path.Combine(instance.State, "completed", Path.GetFileName(file));
            if (File.Exists(file))
            {
                RunTicket ticket;
                try { ticket = Durable.Read<RunTicket>(file); }
                catch (FileNotFoundException)
                {
                    ticket = Durable.Read<RunTicket>(Path.Combine(instance.State, "completed", Path.GetFileName(file)));
                }
                if (ticket.Runs == null) throw new BatchBusyException();
                if (ticket.RunnerId == instance.Id && ticket.Identity.Batch == id && ticket.Runs.Contains(run))
                    return ticket.Identity;
            }
        }
        throw new InvalidDataException("未找到可核对的运行身份。");
    }
}
