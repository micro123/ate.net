using Ate;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void PcsReports(string root)
    {
        var p = Laboratory().SimulateMissing(34);
        var baseProject = p.Create("Clauses",[34,1]);
        var project = baseProject with { Blocks = [
            PcsPlan.Inspection(34), new("value",BlockKind.Constant,"数值",Value:3,Unit:"V"),
            new("v",BlockKind.Report,"同步读数",Input:"value",Unit:"V"),
            PcsPlan.Inspection(34,"again"), PcsPlan.Inspection(1) with { Disabled = true },
            new("condition",BlockKind.IfInside,"分支",Input:"value",Low:0,High:1,Unit:"V"),
            PcsPlan.Inspection(3) with { Parent = "condition" }
        ] };
        var batch = VisualRun.Execute(root,project,[new("A",p.Session.Serial)],default).GetAwaiter().GetResult();
        var r = batch.Results.Single();
        Check(r.State == TestRunState.Completed, "report execution " + string.Join(" ",r.Errors));
        var key = new RunKey(batch.Id,r.StationRunId);
        ArchivedRun Read() => new RunArchive(root).ReadAsync(key).GetAwaiter().GetResult();
        var record = Read();
        var template = project.Template!;
        var report = HistoryReport.Build(template,key,record);
        Check(report.Pcs is { Version: PcsReport.Calculation } &&
            report.Pcs.Chapters is [{Status:"合格",Executions:2,Rows.Length:52,Cases.Length:6},{Status:"停用"},{Status:"未执行"}] &&
            report.Pages.SelectMany(x => x).ElementAt(26).Name == "同步读数", "clause mapping and execution order");
        Check(record.Snapshot?.Digest() == project.Digest(), "report snapshot");
        Reject(() => HistoryReport.Build(template,key,record with { Snapshot = null }));
        Reject(() => HistoryReport.Build(template,key,record with { Snapshot = project with { Name = "Wrong" } }));
        (project with { Name = "Changed" }).Save(Path.Combine(batch.Directory, "source.atevis"));
        var altered = Read();
        Check(!altered.IntegrityVerified && altered.Snapshot == null, "tamper detection");
        Reject(() => HistoryReport.Build(template,key,altered));
        Reject(() => report.ExportAsync(root,key,template,Path.Combine(root,"rejected.html")).GetAwaiter().GetResult());
    }
}
