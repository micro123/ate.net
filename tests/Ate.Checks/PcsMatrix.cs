using Ate;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void PcsMatrix(string root)
    {
        MeasurementMatrix(root);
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
            Check(batch.DataFile?.Saved == true, batch.DataFile?.Message ?? "missing PCS data status");
            Check(CheckPcsData(batch.DataFile!.File!, full) == simulated.Cases.Sum(c => c.Capture!.Mapping.Length),
                "one set of recorded channels per case in " + category);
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

    private static void MeasurementMatrix(string root)
    {
        var specs = PcsPlan.Measures.Values.ToArray();
        int[] items = specs.Select(s => s.Item).Distinct().Order().ToArray();
        Check(items.SequenceEqual([2, ..Enumerable.Range(37,19)]), "specialist catalog");
        var readings = specs.Select(s => new PcsMeasurement(s.Code,"POINT-" + s.Code,"SIM-" + s.Code,
            s.Fields.Select(f => f.Choices != null ? f.Max : Math.Clamp(1d,f.Min,f.Max)).ToArray())).ToArray();
        var plan = Laboratory() with { Measurements = readings };
        foreach (var row in readings)
        {
            Reject(() => (row with { Values = row.Values[..^1] }).Validate());
            foreach (var (field,i) in row.Spec.Fields.Select((f,i) => (f,i)))
            {
                double[] invalid = [..row.Values];
                invalid[i] = field.Choices != null ? field.Max + 1 : double.NaN;
                Reject(() => (row with { Values = invalid }).Validate());
            }
            foreach (var category in PcsCatalog.Categories)
            {
                var result = row.Read(plan with { Category = category });
                Check(result.Length > 0 && result.All(r => r.Value == null || double.IsFinite(r.Value.Value)),
                    category + " " + row.Code);
            }
        }
        var project = plan.Create("SpecialistMatrix",items);
        var package = RunPackage.Open(RunPackage.Publish(root,project));
        Check(package.Visual!.Digest() == project.Digest(), "specialist package");
        var batch = package.RunAsync(root,[new("A", plan.Session.Serial)],default,_ => {}).GetAwaiter().GetResult();
        var run = batch.Results.Single();
        Check(run.State == TestRunState.Completed && run.EvidenceComplete, "specialist run " + string.Join(" / ",run.Errors));
        var key = new RunKey(batch.Id,run.StationRunId);
        var record = new RunArchive(root).ReadAsync(key).GetAwaiter().GetResult();
        var report = HistoryReport.Build(project.Template!,key,record);
        var html = report.Html();
        Check(record.ReportVerified && record.IntegrityVerified && report.Pcs!.Chapters.Length == items.Length &&
            report.Pcs.Chapters.All(c => c.Status != "合格" && c.Measurements.Length > 0) &&
            readings.All(m => html.Contains(m.Location) && html.Contains(m.Reference)) &&
            File.ReadAllText(Path.Combine(batch.Directory,"reports","A","summary.html")) == html, "specialist report");
        Console.WriteLine($"Specialist report covers {items.Length} items, {specs.Length} forms and {specs.Sum(s => s.Fields.Length)} fields");
    }
}
