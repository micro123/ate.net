using System.Buffers.Binary;
using System.Security.Cryptography;
using Ate.Remote;
using SimpleSharp.TestEngine;
using static Ate.Remote.Protocol;

namespace Ate.Runner;

internal sealed partial class RemoteAccess
{
    private void CheckRead(Peer peer, Guid? batch, long policy)
    {
        Require(peer.Live && policy == Policy, "ScopeChanged");
        Require(AllowHistory || batch != null && peer.DebugBatches.Contains(batch.Value), "HistoryDenied");
        if (batch == null) return;
        Require(!Bench.Jobs.Any(j => j.BatchId == batch && j.Running) && ActiveDebug?.BatchId != batch, "Archiving");
        Require(!_host.Ledger.Holds.ContainsKey(batch.Value), "RecoveryRequired");
    }

    private sealed record CheckedRun(Remote.RunSummary Summary, ArchivedRun Record);

    private async Task<CheckedRun> ReadChecked(RunKey key)
    {
        try
        {
            var identity = _host.Ledger.Identity(key.Batch, key.Run);
            var record = await new RunArchive(Bench.Storage).ReadAsync(key);
            identity.Check(record);
            var run = record.Run;
            return new(new(key.Batch, key.Run, run.StationId, run.Purpose.ToString(), identity.PackageId,
                run.State.ToString(), run.Verdict.ToString(), record.IntegrityVerified, record.ReportVerified,
                run.StartedAt), record);
        }
        catch (InvalidDataException) { throw new RemoteError("EvidenceInvalid"); }
    }

    private async Task<RunDetail> Result(RunnerListener listener, Peer peer, RunQuery query, long policy)
    {
        Require(query.Offset >= 0, "InvalidPage");
        await Post(listener, () => { CheckRead(peer, query.BatchId, policy); return true; });
        var run = await ReadChecked(new(query.BatchId, query.StationRunId));
        var record = run.Record;
        var steps = record.Run.Steps;
        var nodes = record.Snapshot?.Blocks.ToDictionary(b => b.Id);
        var rows = steps.Skip(query.Offset).Take(96).Select((s,i) =>
        {
            string id = s.Outputs.GetValueOrDefault("node")?.Text ?? "";
            var block = nodes?.GetValueOrDefault(id);
            var number = s.Outputs.GetValueOrDefault("value");
            return new StepReading(block?.Id ?? "step-" + (query.Offset + i + 1),
                s.Invocation.InvocationId, number?.Kind == TestValueKind.Number && double.IsFinite(number.Number) ?
                    number.Number : null, LiveFeed.Unit(block?.Unit), s.Verdict.ToString());
        }).ToArray();
        var waves = record.IntegrityVerified ? record.Traces.Take(64)
            .Select(t => new WaveInfo(t.Source, t.Samples.Length, t.Period, LiveFeed.Unit(t.Unit))).ToArray() : [];
        await Post(listener, () => { CheckRead(peer, query.BatchId, policy); return true; });
        int next = query.Offset + rows.Length;
        return new(run.Summary, rows, next < steps.Count ? next : null, waves);
    }

    private async Task<History> History(RunnerListener listener, Peer peer, Page page, long policy)
    {
        Require(page.Offset >= 0 && page.Count is > 0 and <= 24, "InvalidPage");
        await Post(listener, () => { CheckRead(peer, null, policy); return true; });
        var index = await new RunArchive(Bench.Storage).SearchAsync("");
        var rows = new List<Remote.RunSummary>();
        int busy = index.Processing, missing = index.Unavailable;
        foreach (var row in index.Rows.Skip(page.Offset).Take(page.Count))
        {
            await Post(listener, () => { CheckRead(peer, null, policy); return true; });
            try { rows.Add((await ReadChecked(row.Key)).Summary); }
            catch (BatchBusyException) { busy++; }
            catch (Exception e) when (e is not OutOfMemoryException) { missing++; }
        }
        await Post(listener, () => { CheckRead(peer, null, policy); return true; });
        int next = page.Offset + page.Count;
        return new(rows.ToArray(), next >= 0 && next < index.Rows.Length ? next : null, busy, missing);
    }

    private async Task<Ticket> Artifact(RunnerListener listener, Peer peer, ArtifactQuery query, long policy)
    {
        await Post(listener, () => { CheckRead(peer, query.BatchId, policy); return true; });
        var run = await ReadChecked(new(query.BatchId, query.StationRunId));
        Require(run.Record.IntegrityVerified, "EvidenceInvalid");
        var trace = run.Record.Traces.FirstOrDefault(t => t.Source == query.Id) ?? throw new RemoteError("UnknownArtifact");
        Require(trace.Samples.Length is > 0 and <= 1_000_000, "ArtifactTooLarge");
        var bytes = new byte[trace.Samples.Length * sizeof(double)];
        for (int i = 0; i < trace.Samples.Length; i++)
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * sizeof(double)), trace.Samples[i]);
        var ticket = new Ticket(Guid.NewGuid(), Convert.ToHexString(SHA256.HashData(bytes)), "download", bytes.Length);
        return await Post(listener, () =>
        {
            CheckRead(peer, query.BatchId, policy);
            Require(_transfers.Count < 4 && !_transfers.Values.Any(t => t.Owner == peer), "TransferBusy");
            _transfers.Add(ticket.TransferId, new(peer, ticket, _time.GetTimestamp(), download:bytes));
            return ticket;
        });
    }
}
