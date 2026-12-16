using Ate;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void PcsMatrix(string root)
    {
        int combinations = 0;
        foreach (string category in PcsCatalog.Categories)
        {
            var template = new PcsPlan { Category = category };
            foreach (string mode in PcsCatalog.Modes)
            foreach (bool factory in new[] {true,false})
            {
                var p = template with { Mode = mode, Factory = factory };
                int[] items = p.Listed.Select(i => i.Number).ToArray();
                foreach (int n in items) p = p.AddPreset(n);
                string id = $"Selection-{++combinations}";
                var project = p.Create(id);
                string path = Path.Combine(root,id + ".atevis");
                project.Save(path);
                var opened = VisualProject.Read(path);
                var package = RunPackage.Open(RunPackage.Publish(root,opened));
                Check(package.Visual!.Digest() == project.Digest() && opened.EnabledInspections().SequenceEqual(items) &&
                    items.All(n => p.Prepare(n) is {Conflict:0,Recorded:0,Extra:0}) &&
                    p.Cases.Length == items.Sum(n => p.Preset(n).Length), "selection " + category + " " + mode + " " + factory);
            }
            int[] all = PcsCatalog.All.Select(i => i.Number).ToArray();
            var simulated = all.Aggregate(template,(plan,n) => plan.SimulateMissing(n));
            simulated.Validate();
            foreach (var c in all.Select(simulated.Prepare))
                Check(!c.NeedsData, $"{category} case coverage {c.Item.Title}: {c.Recorded} / {c.Expected}");
            var full = simulated.Create("Complete-" + category,all);
            var frozen = RunPackage.Open(RunPackage.Publish(root,full));
            var batch = frozen.RunAsync(root,[new("A","SIM-" + category)],default,_ => {}).GetAwaiter().GetResult();
            var run = batch.Results.Single();
            Check(run.State == TestRunState.Completed && run.EvidenceComplete,category + " " + run.State + " " + string.Join(" / ",run.Errors));
            var key = new RunKey(batch.Id,run.StationRunId);
            var record = new RunArchive(root).ReadAsync(key).GetAwaiter().GetResult();
            var report = HistoryReport.Build(full.Template!,key,record);
            var pcs = report.Pcs!;
            Console.WriteLine($"{category} {simulated.Cases.Length} cases / {pcs.Summary}");
            Check(pcs.Chapters.Length == 60 && pcs.Chapters.All(c => c.Executions == 1 && c.Rows.Length != 0) &&
                pcs.Chapters.Where(c => c.Item.Number is 34 or 35).All(c => c.Status == "合格") &&
                pcs.Chapters.Where(c => c.Item.Number is >= 37 and <= 55).All(c => c.Status == "待复核") &&
                run.Verdict == TestVerdict.Indeterminate, "unexpected status " + category + " " +
                string.Join(", ",pcs.Chapters.Where(c => c.Status == "超限").Select(c => c.Heading)));
            string pathHtml = Path.Combine(batch.Directory,"reports","A","summary.html");
            Check(record.Snapshot?.Digest() == full.Digest() && record.IntegrityVerified && record.ReportVerified &&
                File.ReadAllText(pathHtml) == report.Html(), "archive and HTML " + category);
        }
        Check(combinations == 30, "selection coverage");
        Console.WriteLine($"{combinations} selection combinations verified");
    }
}
