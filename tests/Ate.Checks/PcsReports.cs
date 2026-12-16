using Ate;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void PcsReports(string root)
    {
        var p = Laboratory().SimulateMissing(34);
        p = p with { Session = p.Session with { Site = "<场地> & 研发" } };
        string evidence = Path.Combine(root,"report-material.txt");
        File.WriteAllText(evidence,"do not embed this text");
        var attachment = PcsAttachment.Read(evidence);
        var check = new PcsEvidence(PcsCheck.For(34).First().Id, PcsDecision.Pass,"同步核对 <script>","REF",
            "检查","复核",p.Session.Date!.Value,p.ReviewScope(34)) { Attachment = attachment };
        p = p with { Evidence = PcsCheck.For(34).Select(s => check with { CheckId = s.Id }).ToArray() };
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
        int perRun = 26 + p.Evidence.Length;
        Check(report.Pcs is { Version: PcsReport.Calculation } &&
            report.Pcs.Chapters is [{Status:"合格",Executions:2,Cases.Length:6},{Status:"停用"},{Status:"未执行"}] &&
            report.Pcs.Chapters[0].Rows.Length == perRun * 2 &&
            report.Pages.SelectMany(x => x).ElementAt(perRun).Name == "同步读数", "clause mapping and execution order");
        Check(PcsReport.RunSummary(project,record.Run).EndsWith(report.Pcs!.Summary), "runner counts repeated and skipped clauses");
        Check(record.Snapshot?.Digest() == project.Digest(), "report snapshot");
        var html = report.Html();
        double[] samples = new double[10000];
        samples[399] = 10;
        samples[400] = -4;
        var peaks = PcsReport.Peaks(samples,32).ToArray();
        Check(peaks.First() == 0 && peaks.Last() == samples.Length-1 && peaks.SequenceEqual(peaks.Order().Distinct()) &&
            peaks.Contains(399) && peaks.Contains(400), "preserve opposite peaks in temporal order");
        Check(html.Split("<figure>").Length == 4 && html.Contains("Pdc (kW)") && !html.Contains("NaN") &&
            !html.Contains("Infinity"), "constant channel plots");
        var plot = template with { Plots = new(true,"Pac") };
        Check(HistoryReport.Build(plot,key,record).Html().Split("<figure>").Length == 7, "all cases, selected channel");
        Reject(() => (template with { Plots = new(false,"unknown") }).Validate());
        Check(File.ReadAllText(Path.Combine(batch.Directory,"reports","A","summary.html")) == html &&
            html.Contains("条款总览") && html.Contains("§9.14 / §8.1.11") && html.Contains("停用") &&
            html.Contains("未执行") && html.Contains("模拟数据 SHA-256") && html.Contains("C34-01") &&
            html.Contains("同步核对 &lt;script&gt;") && !html.Contains("<script>") && html.Contains("&lt;场地&gt; &amp; 研发") &&
            html.Contains(attachment.Hash) && !html.Contains("do not embed this text"), "PCS report and material references");
        var sections = PcsReport.DefaultSections().Reverse().Select(f => f.Key == "checks" ? f with { Visible=false } : f).ToArray();
        var rearranged = template with { PcsSections = sections };
        var filtered = HistoryReport.Build(rearranged,key,record).Html();
        Check(!filtered.Contains(attachment.Hash) && filtered.Contains("当前模板省略") &&
            filtered.IndexOf("id='s-cases'") < filtered.IndexOf("id='s-lab'"), "section template");
        Reject(() => (template with { PcsSections = sections[1..] }).Validate());
        Reject(() => (template with { PcsSections = [sections[1],..sections[1..]] }).Validate());
        var copy = Path.Combine(root,"pcs-report.html");
        report.ExportAsync(root,key,template,copy).GetAwaiter().GetResult();
        Check(File.ReadAllText(copy) == html,"export matches regenerated archive");
        var first = p.Cases[0];
        var cap = first.Capture!;
        var columns = cap.Unpack(first).Columns.Values.ToArray();
        columns[0][0] += 1;
        var another = PcsCapture.Pack(p,first,cap.Source,cap.Clock,cap.StartMs,cap.Mapping,columns);
        var changed = project with { Pcs = p with
        {
            Cases = [first with { Capture = another },..p.Cases[1..]],
            Session = p.Session with { Serial = "OTHER" }
        } };
        ArchivedRun Compare(VisualProject next)
        {
            var other = VisualRun.Execute(root,next,[new("A","OTHER")],default).GetAwaiter().GetResult();
            return new RunArchive(root).ReadAsync(new(other.Id,other.Results.Single().StationRunId)).GetAwaiter().GetResult();
        }
        var second = Compare(changed);
        var left = PcsComparison.Readings(r);
        var right = PcsComparison.Readings(second.Run);
        Check(PcsComparison.Compatible(record,second) && left.Count == 53 &&
            left.Keys.Any(k => right.TryGetValue(k,out double value) && value != left[k]), "PCS history comparison");
        Check(!PcsComparison.Compatible(record,Compare(changed with { Name = "Other" })), "unrelated comparison rejected");
        Reject(() => HistoryReport.Build(template,key,record with { Snapshot = null }));
        Reject(() => HistoryReport.Build(template,key,record with { Snapshot = project with { Name = "Wrong" } }));
        (project with { Name = "Changed" }).Save(Path.Combine(batch.Directory, "source.atevis"));
        var altered = Read();
        Check(!altered.IntegrityVerified && altered.Snapshot == null, "tamper detection");
        Reject(() => HistoryReport.Build(template,key,altered));
        Reject(() => report.ExportAsync(root,key,template,Path.Combine(root,"rejected.html")).GetAwaiter().GetResult());
    }
}
