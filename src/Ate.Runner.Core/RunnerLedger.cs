using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Runner;

internal sealed partial class RunnerLedger(RunnerInstance instance)
{
    private readonly Lock _admission = new();
    private readonly ConcurrentDictionary<Guid, string> _holds = new();
    internal bool Blocked => !_holds.IsEmpty;
    internal IReadOnlyDictionary<Guid, string> Holds => _holds;
    private string Pending => Path.Combine(instance.State, "pending");
    private string FileFor(Guid id) => Path.Combine(Pending, id.ToString("N") + ".json");
    private string Snapshot(string id) => Path.Combine(instance.State, "recovery", id + ".atepkg");
    private string DirectoryFor(Guid id) => Path.Combine(instance.Storage, id.ToString("N"));
    private string Receipt(Guid id) => Path.Combine(DirectoryFor(id), "review.json");

    internal void Hold(Guid batch, string reason)
    {
        lock (_admission) _holds[batch] = reason;
    }

    private void SaveSnapshot(RunPackage package, byte[] bytes)
    {
        // Recovery copies cannot be activated as candidates or used for rollback.
        string file = Snapshot(package.PackageId);
        if (File.Exists(file))
        {
            using var source = File.OpenRead(file);
            if (Convert.ToHexString(SHA256.HashData(source)) != package.PackageId)
                throw new InvalidDataException("签收用的程序快照已损坏。");
            return;
        }
        if (Convert.ToHexString(SHA256.HashData(bytes)) != package.PackageId)
            throw new InvalidDataException("缺少原始运行包快照。");
        Durable.Bytes(file, bytes);
    }

    internal Task<BatchResult> Execute(Guid jobId, RunPackage package, byte[] bytes, StationInput[] inputs,
        string[] checks, CancellationToken token, Action<TestRunResult>? completed = null,
        Action<NodeEvent>? reading = null, Action<Guid>? admitted = null, Action? verifying = null, Devices.ExecutionSelection? selection = null)
    {
        package.ValidateInputs(inputs);
        if (!checks.SequenceEqual(package.Operation.Checks))
            throw new InvalidOperationException("请先逐项核对准备步骤。");
        Task<BatchResult> Run() => ExecuteWithSlot(jobId, package, bytes, inputs, checks, token, completed, reading, admitted, verifying, selection);
        return package.Stations.Independent ? package.Stations.Dispatch(inputs.Single(), token, Run) : Run();
    }

    private async Task<BatchResult> ExecuteWithSlot(Guid jobId, RunPackage package, byte[] bytes, StationInput[] inputs,
        string[] checks, CancellationToken token, Action<TestRunResult>? completed, Action<NodeEvent>? reading,
        Action<Guid>? admitted, Action? verifying, Devices.ExecutionSelection? selection)
    {
        var storage = instance.Storage;
        using var capacity = DataFiles.StorageBudget.Original(storage, inputs.Length, token);
        var batch = Guid.NewGuid();
        var identity = ExecutionIdentity.For(batch, package, selection?.Purpose ?? TestRunPurpose.Simulation, inputs) with
        {
            OmittedItems = selection is { Partial:true } ? string.Join(",",selection.Omitted.Keys.Order()) : null
        };
        var operation = new OperatorAdmission(batch, DateTimeOffset.UtcNow, package.Name, package.Version, package.Digest, inputs, checks);
        var ticket = new RunTicket(instance.Id, jobId, identity, operation, package.Stations.Profile?.Encode(),
            package.Operation.Unique, package.Operation.Review)
            { Submitted = [], RequiresRegistration = true };
        var marker = RunnerPaths.Writing(instance.State, batch);
        string pending = FileFor(batch);
        using var gate = RunnerPaths.BatchLock(instance.State, batch);

        OperatorAdmission Admit()
        {
            lock (_admission)
            {
                token.ThrowIfCancellationRequested();
                if (Blocked) throw new InvalidOperationException("存在待复核的批次，未接纳。");
                SaveSnapshot(package, bytes);
                token.ThrowIfCancellationRequested();
                Durable.Write(pending, ticket);
                try
                {
                    if (ticket.Unique) operation.Reserve(storage);
                }
                catch (ArgumentException)
                {
                    File.Delete(pending); // explicit duplicate, no reservation was made
                    throw;
                }
                ticket = ticket with { Accepted = true };
                Durable.Write(pending, ticket, replace:true);
                Durable.Write(marker, jobId);
                admitted?.Invoke(batch);
            }
            return operation;
        }

        // Never patch StationPlan.Submitted here. Independent jobs share the plan but have separate durable tickets.
        var submissionLock = new Lock();
        void Register(string station, Guid run)
        {
            lock (submissionLock)
            {
                var submitted = new Dictionary<string, Guid>(ticket.Submitted!) { { station, run } };
                var updated = ticket with { Submitted = submitted };
                Durable.Write(pending, updated, replace:true);
                ticket = updated;
            }
        }

        try
        {
            var result = await package.ExecutePrepared(storage, inputs, token, completed, reading, Admit,
                ticket.Submitted == null ? null : Register, selection).ConfigureAwait(false);
            verifying?.Invoke();
            var ids = result.Results.Select(r => r.StationRunId).ToArray();
            await Verify(ticket, ids).ConfigureAwait(false);
            Durable.Write(pending, ticket with { Runs = ids, TemplateFailed = result.TemplateFailed }, replace:true);
            result = await DataFiles.DataExport.Finish(Task.FromResult(result), locked:true).ConfigureAwait(false);
            File.Delete(marker);
            return result;
        }
        catch (Exception error)
        {
            // This must happen before StationPlan.Dispatch hands its permit to
            // another station, even if no UI thread processes callbacks.
            if (ticket.Accepted || File.Exists(pending)) Hold(batch, ticket.SubmissionError() ?? error.Message);
            throw;
        }
    }

    private async Task<TestRunResult[]> Verify(RunTicket ticket, Guid[]? runs, Action<ArchivedRun>? onVerified = null)
    {
        if (ticket.SubmissionError() is { } error) throw new InvalidDataException(error);
        var batch = ticket.Identity.Batch;
        byte[] operation = File.ReadAllBytes(Path.Combine(DirectoryFor(batch), "operation.json"));
        if (!operation.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(ticket.Operation)))
            throw new InvalidDataException("操作记录与准入信息不符。");
        var records = await ticket.Identity.VerifyLocked(instance.Storage, runs, onVerified).ConfigureAwait(false);
        if (ticket.Submitted != null && records.Any(r => ticket.Submitted[r.StationId] != r.StationRunId))
            throw new InvalidDataException("归档运行号与接纳时登记的工位不符。");
        return records;
    }

    private bool Reviewed(RunTicket ticket)
    {
        var file = Receipt(ticket.Identity.Batch);
        if (!File.Exists(file)) return false;
        if (!ticket.Review || !Durable.Read<ReviewReceipt>(file).Matches(ticket.Identity))
            throw new InvalidDataException("签收回执与原批次不符。");
        return true;
    }

    internal void Review(Guid batch)
    {
        if (_holds.ContainsKey(batch)) throw new InvalidOperationException("此批次需要本机复核。");
        var ticket = Durable.Read<RunTicket>(FileFor(batch));
        if (!ticket.Review || ticket.Identity.Batch != batch || ticket.Runs == null)
            throw new InvalidOperationException("不能签收未核验的批次。");
        if (!Reviewed(ticket)) Durable.Write(Receipt(batch), ReviewReceipt.For(ticket.Identity));
    }

    internal void Handoff(Guid batch)
    {
        if (_holds.ContainsKey(batch)) throw new InvalidOperationException("此批次需要本机复核。");
        var ticket = Durable.Read<RunTicket>(FileFor(batch));
        if (ticket.Identity.Batch != batch || ticket.Runs == null || ticket.Review && !Reviewed(ticket))
            throw new InvalidOperationException("请先复核原批次并完成签收。");
        string destination = Path.Combine(instance.State, "completed", Path.GetFileName(FileFor(batch)));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(FileFor(batch), destination);
    }
}
