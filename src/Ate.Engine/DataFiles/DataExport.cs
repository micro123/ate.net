using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using Ate.Components;
using Ate.Devices;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;
using static Ate.DataFiles.DataContainer;

namespace Ate.DataFiles;

public sealed record SaveStatus(bool Saved, string? File, string Message);

internal static class DataExport
{
    internal static string PlanHash(IReadOnlyList<PlannedStep> plan) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan,Json)));

    internal static void PreservePlan(string folder,IReadOnlyList<PlannedStep> plan)
    {
        try
        {
            using var output = new FileStream(Path.Combine(folder,"positions.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(output,plan,Json);
            output.Flush(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The immutable in-memory plan is still available for the original export.
        }
    }

    internal static async Task<BatchResult> Finish(Task<BatchResult> execution, bool locked = false)
    {
        var batch = await execution.ConfigureAwait(false);
        return await Task.Run(async () =>
        {
            SaveStatus status;
            try
            {
                string storage = Directory.GetParent(batch.Directory)!.FullName;
                var archive = new RunArchive(storage);
                using var gate = locked ? null : archive.Enter(batch.Id);
                var expected = batch.Results.ToDictionary(r => r.StationRunId);
                string path = Path.Combine(batch.Directory, "results.atedata");
                await Publish(archive, batch.Id, path, expected, batch.Positions, default).ConfigureAwait(false);
                status = new(true, path, "测试数据已保存");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                status = new(false, null, "测试已结束，数据文件保存失败。 " + e.Message);
            }
            try
            {
                string file = Path.Combine(batch.Directory, "data-status.json");
                string temp = file + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(status with
                        { File = status.Saved ? "results.atedata" : null }, Json));
                    File.Move(temp, file, true);
                }
                finally { File.Delete(temp); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                status = status with { Message = status.Message + "。未写入保存状态。" };
            }
            return batch with { DataFile = status };
        }).ConfigureAwait(false);
    }

    internal static async Task SaveAs(string storage, Guid batch, string target, CancellationToken token)
    {
        var archive = new RunArchive(storage);
        using var gate = archive.Enter(batch);
        var history = await archive.ListLocked(batch).ConfigureAwait(false);
        Require(history.All(r => r.EvidenceComplete), "历史归档尚未通过完整核验");
        await Publish(archive, batch, target, history.ToDictionary(r => r.StationRunId), [], token, false)
            .ConfigureAwait(false);
    }

    private static async Task Publish(RunArchive archive, Guid batch, string target,
        Dictionary<Guid, TestRunResult> expected, PlannedStep[] plan, CancellationToken token, bool initial = true)
    {
        Require(expected.Count is >= 1 and <= 256, "没有可封装的工位运行或运行数超过 256");
        target = Path.GetFullPath(target);
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string folder = archive.BatchDirectory(batch);
        if (plan.Length == 0 && expected.Values.Any(r => r.Inputs.ContainsKey("positionHash")))
        {
            var source = RunPackage.ReadSnapshot(Path.Combine(folder,"positions.json"),MaxManifest,token);
            plan = Decode<PlannedStep[]>(source);
        }
        string? hash = plan.Length == 0 ? null : PlanHash(plan);
        Require(expected.Values.All(r => r.Inputs.GetValueOrDefault("positionHash")?.Text == hash), "展开计划摘要不符");
        using var capacity = StorageBudget.Copy(Path.GetDirectoryName(target)!,token);
        using var writer = RunnerPaths.Exclusive(Path.Combine(folder, "data-export.lock"));
        try
        {
            var parts = new List<Part>();
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen:true))
                {
                    await foreach (var record in archive.ReadBatchLocked(batch, expected.Count, [..expected.Keys], portable:true)
                        .ConfigureAwait(false))
                    {
                        token.ThrowIfCancellationRequested();
                        var run = record.Run;
                        var original = expected[run.StationRunId];
                        Require(record.FilesVerified && original.StationId == run.StationId && original.DutId == run.DutId &&
                            original.CampaignId == run.CampaignId && original.Purpose == run.Purpose && original.Simulation == run.Simulation &&
                            run.Inputs.GetValueOrDefault("positionHash")?.Text == hash &&
                            original.PlanHash == run.PlanHash && PlanIdentity.Of(original) == PlanIdentity.Of(run) &&
                            original.Verdict == run.Verdict && original.State == run.State &&
                            (initial || record.IntegrityVerified && record.ReportVerified), "归档来源、附件或回执不符");
                        var station = Project(zip, folder, batch, record, plan, expected.Count, initial, token);
                        parts.Add(Write(zip, $"index/{parts.Count}", JsonSerializer.SerializeToUtf8Bytes(station, Json)));
                        Require(file.Position <= MaxFile);
                    }
                    var index = new FileIndex(PortableData.Format, batch, DateTimeOffset.UtcNow, plan, [..parts]);
                    Write(zip, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(index, Json));
                }
                file.Flush(true);
            }
            string identity;
            using (var check = new PortableData(temp, token))
            {
                check.Verify(token);
                identity = check.Identity;
            }
            token.ThrowIfCancellationRequested();
            if (!File.Exists(target)) File.Move(temp, target);
            else
            {
                using var existing = new PortableData(target, token);
                Require(existing.Identity == identity, "目标已存在且内容不同，请另存");
                existing.Verify(token);
            }
        }
        finally { File.Delete(temp); }
    }

    private static StationData Project(ZipArchive zip, string folder, Guid batch, ArchivedRun record,
        PlannedStep[] plan, int runs, bool initial, CancellationToken token)
    {
        var run = record.Run;
        var id = run.StationRunId;
        var summary = new RunSummary(new(batch, id), run.DutId, run.StationId, run.StartedAt, run.Purpose, run.State,
            run.Verdict, record.IntegrityVerified, run.Simulation, run.RetestGroupId, PlanIdentity.Of(run));
        var calls = run.Steps.Select(s =>
        {
            var inv = s.Invocation;
            Require(inv.StationRunId == id && inv.StationId == run.StationId && inv.DutId == run.DutId);
            int? position = null;
            if (plan.Length != 0)
                foreach (var segment in inv.StepPath.Split('/'))
                    if (segment.StartsWith('n') && int.TryParse(segment.AsSpan(1), out int n))
                    { position = n; break; }
            return new DataCall(inv.InvocationId, inv.StepPath, inv.IterationPath, inv.Attempt, position,
                s.Outputs.GetValueOrDefault("node")?.Text, s.State, s.Verdict, s.RetiredAtUtc);
        }).ToArray();
        var series = new List<DataSeries>();
        var values = new PublicValues(zip,id);
        void Add(MeasurementSeries item, Guid? owner = null)
        {
            if (item.Count == 0) return;
            var blocks = new List<Part>();
            var stride = item.HasOriginalTimes ? 16 : 8;
            for (int start = 0; start < item.Count; start += MaxBlock / stride)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(item.Count - start, MaxBlock / stride);
                byte[] bytes = new byte[count * stride];
                for (int j = 0; j < count; j++)
                {
                    BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(j * stride), item[start + j]);
                    if (stride == 16) BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(j * stride + 8), item.Position(start + j));
                }
                blocks.Add(Write(zip, $"{id:N}/samples/{series.Count}/{blocks.Count}", bytes));
            }
            bool single = owner.HasValue || item.Key.StartsWith("wave/", StringComparison.Ordinal);
            Guid?[] refs = single ? [owner ?? item.Invocation(0)] : Enumerable.Range(0, item.Count).Select(item.Invocation).ToArray();
            series.Add(new(item.Key, item.Title, item.Unit, item.Rule, item.Limits, item.Position(0), item.PeriodMs,
                item.HasOriginalTimes, item.Count, refs, item.OriginalVerdicts, [..blocks]));
        }
        foreach (var item in MeasurementBook.Read(run, record.Snapshot, record.Traces)) Add(item);
        if (record.Snapshot is { } project)
        {
            var nodes = project.Blocks.ToDictionary(b => b.Id);
            foreach (var step in run.Steps.Where(s => s.State == TestStepState.Completed))
            {
                if (step.Outputs.GetValueOrDefault("node")?.Text is not string node || !nodes.TryGetValue(node, out var b)) continue;
                Guid invocation = step.Invocation.InvocationId;
                if (project.Schema >= 6 && b.Kind == BlockKind.Device)
                    foreach (var (name,kind) in DeviceEvidence.Public)
                        if (step.Outputs.TryGetValue(name, out var value))
                            values.Project(invocation, node + "/" + name, OutputType.Basic(kind), value);
                if (b.Kind == BlockKind.Channel)
                {
                    var key = b.Values.Split('/');
                    if (key.Length == 3) Add(RecordSet.Read(project.Tables ?? [], b.Values, token, step), invocation);
                    else
                    {
                        var row = project.InspectionPlan()!.Cases.Single(r => r.Id == key[0]);
                        Add(MeasurementBook.Channels(row, token).Single(s => s.Key == b.Values), invocation);
                    }
                }
                if (b.Kind == BlockKind.Inspection)
                {
                    // A completed invocation owns only its clause's captured channels.
                    int item = PcsCatalog.Resolve(b).Number;
                    foreach (var row in project.Pcs!.Cases.Where(c => c.Item == item))
                        foreach (var channel in MeasurementBook.Channels(row, token)) Add(channel, invocation);
                }
                if (b.Component == null) continue;
                var component = project.ResolveComponent(b.Component);
                var library = project.Libraries!.Single(l => l.Pin.Id == b.Component.Package).Pin;
                Require(step.Outputs.GetValueOrDefault("digest")?.Text == library.Digest &&
                    step.Outputs.GetValueOrDefault("component")?.Text == b.Component.Node &&
                    step.Outputs.GetValueOrDefault("extensionHash")?.Text == component.Managed?.Module.Digest,
                    "组件结果来源不符");
                foreach (var port in component.Outputs)
                    values.Project(invocation, node+"/"+port.Key, port.Type.ArchivedType(),step.Outputs["out_"+port.Key]);
                foreach (var link in b.Component.Inputs.Where(l => l.Table != null))
                {
                    var table = project.Tables!.Single(t => t.Key == link.Table);
                    Require(table.Receipt().Equals(step.Inputs[link.Key]), "记录表回执不符");
                    values.Project(invocation, "table/"+table.Key,table.Type,table.Rows);
                    foreach (var row in table.Records)
                        foreach (var col in row.Columns.Where(c => table.Type.VisibleFields.Any(f => f.Key == c.Key && f.Type.Trace)))
                            Add(row.Read(table.Reference(row.Row, col.Key), col.Key, token, step), invocation);
                }
            }
        }
        string origin = record.Snapshot switch
        {
            { DeviceRoles:not null } when RunData.LocalMeasurement(run) => "本机实测",
            { HasPanel:true } => "独立界面",
            { Tables:not null } or { HasInspectionPlan:true } => "冻结记录或复算",
            { DeviceRoles:not null } when run.Simulation => "设备仿真",
            _ when run.PlanId == "script-bench" => "脚本",
            _ when run.Simulation => "内置仿真",
            _ => "来源未证明"
        };
        if (origin != "来源未证明" && run.Inputs.GetValueOrDefault("coverage")?.Text is { } coverage)
            origin += " · 部分 " + coverage;
        string? calculation = run.Inputs.GetValueOrDefault("inspectionMethod")?.Text ?? run.Inputs.GetValueOrDefault("pcsMethod")?.Text;
        if (run.Inputs.GetValueOrDefault("statisticsMethod")?.Text is { } stats)
            calculation = calculation == null ? stats : calculation + "+" + stats;
        return new(summary, run.CampaignId, run.Inputs.GetValueOrDefault("packageId")?.Text,
            run.Inputs.GetValueOrDefault("stationProfileHash")?.Text, run.PlanHash, run.FinishedAt, record.ReportVerified,
            calls, [..series], PortableJournal.WriteLog(zip, folder, run, runs, initial, token),
            values.Finish(),origin,calculation);
    }
}
