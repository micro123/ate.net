using Ate;
using Ate.Components;
using Ate.Outputs;
using Ate.Pcs.Analysis;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    internal static void InspectionMatrix(string root,string[] args)
    {
        var prior = AppContext.GetData("Ate.ExtensionRoot");
        string directory = Path.Combine(root,"extensions");
        AppContext.SetData("Ate.ExtensionRoot",directory);
        try
        {
            var library = PcsAnalysis.Stage(directory);
            string file = Path.Combine(root,"PCS.atelib");
            library.Save(file);
            library = ComponentLibrary.Read(file);
            File.Delete(file);
            string? selected = args.FirstOrDefault(a => a.StartsWith("--category="))?.Split('=')[1];
            if (selected != null && !PcsCatalog.Categories.Contains(selected)) throw new ArgumentException("category");
            int count = 0;
            int[] items = PcsCatalog.All.Select(item => item.Number).ToArray();
            foreach (var category in PcsCatalog.Categories.Where(c => selected == null || c == selected))
            {
                var plan = items.Aggregate(new PcsPlan { Category=category },(p,n) => p.SimulateMissing(n));
                var legacy = plan.Create("Suite-"+category,items);
                var next = legacy.Upgrade(library).Project;
                int total = next.Tables!.Sum(t => t.Records.Length);
                Check(total == plan.Cases.Length && total == (category switch { "B2"=>418,"B3"=>440,_=>546 }),"captured case count");
                count += total;
                Console.WriteLine($"Checking {category}: {total} cases / {next.Bytes().Length} bytes");
                var report = CompareInspection(root,legacy,next);
                Check(report.Pcs!.Chapters.Count(c => c.Status == "合格") ==
                    (category switch { "B1"=>20,"B2"=>18,"B3"=>17,_=>21 }) && report.Pcs.Chapters.All(c => c.Status != "超限"),
                    "status counts " + report.Pcs.Summary);
                Console.WriteLine($"{category} / {report.Pcs.Summary} / {report.Pages.Sum(p => p.Length)} rows");
            }
            if (selected == null)
            {
                Check(count == 2496,"all categories");
                var blank = PcsExamples.Complete();
                var empty = CompareInspection(root,blank,blank.Upgrade(library).Project);
                Check(empty.Pcs!.Chapters.All(c => c.Status == "待复核"),"all pending without data");
                InspectionForms(root,library);
                InspectionOptions(root,library);
            }
        }
        finally { AppContext.SetData("Ate.ExtensionRoot",prior); }
    }

    private static HistoryReport CompareInspection(string root,VisualProject source,VisualProject project)
    {
        var plan = source.Pcs!;
        var frozen = RunPackage.Open(RunPackage.Publish(root,project));
        var serial = plan.Session.Serial == "" ? "DEMO-"+plan.Category : plan.Session.Serial;
        var batch = frozen.RunAsync(root,[new("A",serial)],default).GetAwaiter().GetResult();
        var run = batch.Results.Single();
        Check(run.State == TestRunState.Completed && run.EvidenceComplete,"suite run "+run.State+" "+
            string.Join(" / ",run.Errors.Take(4))+" "+string.Join(" / ",run.Steps.Where(s => s.State != TestStepState.Completed)
                .Select(s => s.Invocation.StepPath+" "+string.Join(",",s.Diagnostics)).Take(3)));
        var key = new RunKey(batch.Id,run.StationRunId);
        var record = new RunArchive(root).ReadAsync(key).Result;
        var report = HistoryReport.Build(project.Template!,key,record);
        var chapters = report.Pcs!.Chapters;
        Check(record.ReportVerified && record.IntegrityVerified && record.Snapshot!.Digest() == project.Digest() &&
            chapters.Length == source.EnabledInspections().Length && chapters.All(c => c.Executions == 1) &&
            report.Html() == File.ReadAllText(Path.Combine(batch.Directory,"reports","A","summary.html")),"snapshot and HTML");
        var outputs = VisualOutputs.History(record);
        var archive = record.Snapshot!.InspectionPlan()!;
        Check(LibraryFile.Encode(archive).SequenceEqual(LibraryFile.Encode(plan)),"identical input plan and evidence");
        foreach (var chapter in chapters)
        {
            int n = chapter.Item.Number;
            var expected = plan.Evaluate(chapter.Item,default);
            var step = run.Steps.Single(s => s.Outputs.GetValueOrDefault("clause")?.Text == n.ToString());
            var lines = ComponentLine.Read(step.Outputs).ToArray();
            Check(PcsFinding.Overall(expected) == step.Verdict && lines.Length == expected.Length &&
                chapter.Rows.Length == expected.Length,$"item {n} rows {lines.Length}/{expected.Length} or verdict {step.Verdict}/{PcsFinding.Overall(expected)}");
            for (int i=0;i<expected.Length;i++)
            {
                var e = expected[i];
                var a = lines[i];
                Check((a.Name,a.Number,a.Unit,a.Verdict,a.Text,a.Rule) == (e.Name,e.Value,e.Unit,e.Verdict,e.Text,e.Rule),
                    $"item {n} row {i} expected {e} got {a}");
            }
            var snap = outputs.Snapshots.Single(s => s.Identity.Invocation == step.Invocation.InvocationId && s.Identity.Output == "result");
            var cases = snap.Root.Field("cases");
            Check(cases.Value!.Items.Count == chapter.Cases.Length &&
                snap.Root.Field("verdict").Value!.Text == step.Verdict.ToString(),"public cases and verdict "+n);
            var first = chapter.Cases.FirstOrDefault(c => c.Capture != null);
            if (first != null)
            {
                string channel = plan.RequiredChannels(first)[0];
                var row = cases.Row(first.Id);
                var series = snap.ReadSeries(row.Field(channel).Value!.Text!,default);
                Check(series.Count == first.Count && series.Unit == PcsCapture.Channels[channel] &&
                    series.PeriodMs == (first.Ordinal ? null : first.PeriodMs) &&
                    series.Invocation(0) == snap.Identity.Invocation,"sample origin " + first.Id);
            }
        }
        return report;
    }

    private static void InspectionOptions(string root,ComponentLibrary library)
    {
        int index = 0;
        foreach (string category in PcsCatalog.Categories)
        foreach (string mode in PcsCatalog.Modes)
        foreach (bool factory in new[] { true,false })
        {
            var settings = new PcsPlan { Category=category,Mode=mode,Factory=factory };
            var active = settings.Listed.Select(i => i.Number).ToArray();
            var declared = library.Catalog!.Sections.Where(s => factory ? s.Factory : s.Modes.Contains(mode))
                .Select(s => int.Parse(library.Nodes.Single(n => n.Key == s.Node).Clause));
            Check(declared.SequenceEqual(active),"mode and factory selection");
            var plan = active.Aggregate(settings,(p,n) => p.AddPreset(n));
            var source = plan.Create("Choice"+(++index));
            var converted = source.Upgrade(library).Project;
            var file = Path.Combine(root,"Choice.atevis");
            converted.Save(file);
            var opened = VisualProject.Read(file);
            var package = RunPackage.Open(RunPackage.Publish(root,opened));
            Check(package.Visual!.Digest() == converted.Digest() && package.Visual.EnabledInspections().SequenceEqual(active)
                && opened.InspectionPlan()!.Cases.Length == plan.Cases.Length,"choice "+index);
        }
        Check(index == 30,"all combinations");
        Console.WriteLine("All 30 options, 2496 simulated cases, 60 chapters per category, blank and specialist projects passed");
    }

    private static void InspectionForms(string root,ComponentLibrary library)
    {
        var forms = PcsPlan.Measures.Values.ToArray();
        var readings = forms.Select(s => new PcsMeasurement(s.Code,"POINT-"+s.Code,"SIM-"+s.Code,
            s.Fields.Select(f => f.Choices != null ? f.Max : Math.Clamp(1d,f.Min,f.Max)).ToArray())).ToList();
        readings.Add(new("barrier","BOUNDARY","SIM-49",[2]));
        var plan = Laboratory() with { Measurements=readings.ToArray() };
        var old = plan.Create("StudyForms",forms.Select(s => s.Item).Distinct().Order());
        var report = CompareInspection(root,old,old.Upgrade(library).Project);
        var test = report.Pcs!.Chapters.Single(c => c.Item.Number == 49);
        Check(test.Rows.Any(r => r.Verdict == "超限") && test.Rows.Any(r => r.Verdict == "合格") &&
            test.Status == "超限" && report.Pcs.Chapters.Length == 20,"specialist form boundaries");
        Console.WriteLine($"Verified {forms.Length} specialist forms and {forms.Sum(f => f.Fields.Length)} fields");
    }
}
