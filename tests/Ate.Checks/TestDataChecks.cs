using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using Ate;
using Ate.DataFiles;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    // Read an independent Runner installation's one-batch result on the test host.
    internal static async Task VerifyBatch(string storage)
    {
        var archive = new RunArchive(storage);
        var index = await archive.SearchAsync("");
        using var data = new PortableData(Directory.EnumerateFiles(storage, "*.atedata", SearchOption.AllDirectories).Single());
        data.Verify(default);
        Check(index.Rows.Length > 0 && index.Unavailable == 0 && data.Stations.Length == index.Rows.Length,
            "portable data and local history have the same completed stations");
        foreach (var row in index.Rows)
        {
            var station = data.Stations.Single(s => s.Summary.Key == row.Key);
            var record = await archive.ReadAsync(row.Key);
            Check(row is { Complete: true, Simulation: true } && record.ReportVerified && record.IntegrityVerified &&
                station.ReportVerified && station.Summary.Station == row.Station && station.Summary.Serial == row.Serial &&
                station.Summary.Verdict == row.Verdict, "station result and report " + row.Station);
            Check(station.Log.Complete && station.Log.Kept > 0 && station.Series.Sum(series => series.Count) > 0,
                "complete event log and measurements " + row.Station);
        }
        int events = data.Timeline().Count();
        Check(events == data.Stations.Sum(s => s.Log.Kept), "combined log count");
        Console.WriteLine($"Verified {index.Rows.Length} stations, {events} events and " +
            $"{data.Stations.Sum(s => s.Series.Sum(series => series.Count))} samples from the installed Runner.");
    }

    private static int CheckPcsData(string file, VisualProject project)
    {
        using var data = new PortableData(file);
        data.Verify(default);
        var station = data.Stations.Single();
        var clauses = project.Blocks.Where(b => b.Kind == BlockKind.Inspection)
            .ToDictionary(b => b.Id, b => PcsCatalog.Resolve(b).Number);
        var channels = project.Pcs!.Cases.Where(c => c.Capture != null)
            .SelectMany(c => c.Capture!.Mapping.Select(m => (Key: c.Id + "/" + m.Channel, c.Item, c.Count)))
            .ToDictionary(c => c.Key);
        var expected = new HashSet<(Guid, string)>();
        foreach (var call in station.Calls)
            if (call.State == TestStepState.Completed && call.Node != null &&
                clauses.TryGetValue(call.Node, out int item))
                foreach (var column in channels.Values.Where(c => c.Item == item))
                    expected.Add((call.Id, column.Key));
        int count = expected.Count;
        foreach (var series in station.Series)
        {
            if (!channels.TryGetValue(series.Key, out var column)) continue;
            Check(series.Calls is [Guid call] && expected.Remove((call, series.Key)) && series.Count == column.Count,
                "unexpected PCS channel, invocation or point count " + series.Key);
        }
        Check(expected.Count == 0, "missing PCS channels");
        Console.WriteLine($"{project.Name} verified {count} PCS channel bindings in {new FileInfo(file).Length:N0} bytes.");
        return count;
    }

    private static void RepeatedPcsData(string root)
    {
        var plan = Laboratory().SimulateMissing(34).SimulateMissing(35);
        var project = plan.Create("Repeated", [34, 35]) with
        {
            Blocks = [PcsPlan.Inspection(34), PcsPlan.Inspection(35) with { Disabled = true },
                PcsPlan.Inspection(34, "second")]
        };
        var package = RunPackage.Open(RunPackage.Publish(root, project));
        var batch = package.RunAsync(root, [new StationInput("A", plan.Session.Serial)], default).GetAwaiter().GetResult();
        Check(batch.DataFile?.Saved == true, batch.DataFile?.Message ?? "missing PCS data status");
        int expected = 2 * plan.Cases.Where(c => c.Item == 34).Sum(c => c.Capture!.Mapping.Length);
        Check(expected > 0 && CheckPcsData(batch.DataFile!.File!, project) == expected, "repeated inspection captures");
        string copy = Path.Combine(root, "pcs-copy.atedata");
        DataExport.SaveAs(root, batch.Id, copy, default).GetAwaiter().GetResult();
        Check(CheckPcsData(copy, project) == expected, "repeated inspection history export");
    }

    internal static void TestData(string root)
    {
        Directory.CreateDirectory(root);
        // The test directory can be on a separate mount (for example tmpfs).
        // Leave headroom for other writes while keeping less than a copy needs.
        var free = new DriveInfo(RunnerPaths.Canonical(root)).AvailableFreeSpace;
        using (StorageBudget.Reserve(root, free - (64L << 20), default))
        {
            try { using var second = StorageBudget.Copy(Path.Combine(root,"other"),default); throw new Exception("overcommitted"); }
            catch (IOException) { }
        }
        var project = VisualExamples.LoadSweep();
        var package = RunPackage.Open(RunPackage.Publish(root, project));
        var batch = package.RunAsync(root, "ABCD".Select(c => new StationInput(c.ToString(), "DATA-"+c)).ToArray(),
            default).GetAwaiter().GetResult();
        Check(batch.DataFile?.Saved == true, batch.DataFile?.Message ?? "missing save status");
        var copy = Path.Combine(root, "offline.atedata");
        File.Copy(batch.DataFile!.File!, copy);
        using var data = new PortableData(copy);
        data.Verify(default);
        Check(data.Stations.Length == 4 && data.Stations.All(s => s.Log.Complete && s.ReportVerified),
            "four stations with confirmed logs " + string.Join(",",data.Stations.Select(s => s.Log.Source)));
        var d = data.Stations.Single(s => s.Summary.Station == "D");
        var voltage = d.Series.Single(s => s.Key == "item/test");
        var samples = data.Load(voltage);
        Check(samples.Count == 2 && samples.Failures == 1 && Math.Abs(samples[1] - 4.92) < 1e-9, "early exit");
        Check(data.Events(d).Any(e => e.Abnormal && e.Invocation == voltage.Calls[1]), "failure receipt");
        var a = data.Stations.Single(s => s.Summary.Station == "A");
        var reference = new DataAnalysis(data, a, a.Series.Single(s => s.Key == "item/test"));
        var candidate = new DataAnalysis(data, d, voltage);
        Check(candidate.Axes(1).Single().Value == .5 && Math.Abs((candidate.Difference(reference, 1) ?? 0) + .075) < 1e-9,
            "compare by expanded scan point");
        var selected = DataAnalysis.Calculate(samples, 1, 2);
        Check(selected.Valid == 2 && selected.Failures == 1 && Math.Abs(selected.Mean!.Value - 4.965) < 1e-9 &&
            Math.Abs(selected.Span!.Value - .09) < 1e-9 && DataAnalysis.Calculate(samples,1.1,1.9).Valid == 0 &&
            DataAnalysis.Calculate(samples,1,1).Deviation == null, "selection and exact intersection");
        candidate.Export(Path.Combine(root,"points.csv"),1,2,false,default);
        candidate.Export(Path.Combine(root,"points.svg"),1,2,true,default);
        Reject(() => candidate.Export(copy,1,2,false,default));
        for (int n = 1; n <= 256; n++)
        {
            var (rows, bytes) = PortableJournal.Budget(n);
            Check(n*rows <= 262144 && n*bytes <= 128 << 20, "budget");
        }
        var report = Directory.GetFiles(batch.Directory, "result.json", SearchOption.AllDirectories).First();
        Check(LegacyData.Read(report).Series.Length > 0 &&
            LegacyData.Read(Path.Combine(Path.GetDirectoryName(report)!,"measurements.csv")).Series.Length == 0, "legacy reports");
        string monitor = Path.Combine(root, "monitor.csv");
        samples.Export(monitor,null,"test",default);
        Check(LegacyData.Read(monitor).Series.Single().Failures == 1,"monitor import preserves judgement");
        var history = Path.Combine(root, "history.atedata");
        DataExport.SaveAs(root,batch.Id,history,default).GetAwaiter().GetResult();
        using (var saved = new PortableData(history))
        {
            saved.Verify(default);
            Check(saved.Identity == data.Identity, "same content after archive export");
        }
        DataExport.SaveAs(root,batch.Id,history,default).GetAwaiter().GetResult();
        var original = File.ReadAllBytes(copy);
        var timeline = data.Timeline().ToArray();
        Check(timeline.Length == data.Stations.Sum(s => s.Log.Kept) &&
            timeline.SequenceEqual(timeline.OrderBy(e => e.Utc).ThenBy(e => e.Run).ThenBy(e => e.Sequence)), "merged UTC timeline");
        var comparison = DataComparison.Collect([copy,history],candidate,1,2,default);
        Check(comparison.Count(r => r.Status == "") == 4 && comparison.Count(r => r.Status=="重复副本")==4 &&
            comparison.Where(r => r.Status == "").Sum(r => r.Stats!.Valid)==8, "deduplicate exported copies");
        string conflicting = Path.Combine(root,"conflict.atedata");
        File.Copy(copy,conflicting);
        using (var zip = System.IO.Compression.ZipFile.Open(conflicting,System.IO.Compression.ZipArchiveMode.Update))
        {
            int slot = Array.IndexOf(data.Stations,d);
            var parts = data.Index.Stations.ToArray();
            var changed = d with { Series=d.Series.Select(s => s==voltage ? s with { Unit="mV" } : s).ToArray() };
            zip.GetEntry(parts[slot].Name)!.Delete();
            parts[slot] = DataContainer.Write(zip,parts[slot].Name,System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(changed,DataContainer.Json));
            zip.GetEntry("manifest.json")!.Delete();
            DataContainer.Write(zip,"manifest.json",System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(data.Index with { Stations=parts },DataContainer.Json));
        }
        foreach (var paths in new[] { new[] { copy,conflicting }, new[] { conflicting,copy } })
        {
            comparison = DataComparison.Collect(paths,candidate,1,2,default);
            Check(comparison.Count(r => r.Status.Contains("冲突") && r.Stats == null)==2 &&
                comparison.Count(r => r.Status == "")==3, "conflicting measurement must exclude both copies");
        }
        var corrupted = Path.Combine(root, "corrupt.atedata");
        int offset = original.AsSpan().IndexOf(BitConverter.GetBytes(samples[1]));
        Check(offset > 0,"raw little-endian sample present");
        original[offset] ^= 1;
        File.WriteAllBytes(corrupted,original);
        using (var broken = new PortableData(corrupted))
        {
            Reject(() => broken.Verify(default));
            Check(broken.Events(broken.Stations[0]).Any(), "independent logs survive damaged samples");
        }
        var logFile = Path.Combine(batch.Directory,"data","journals",d.Summary.Key.Run.ToString("N")+".jsonl");
        File.Delete(logFile);
        string missing = Path.Combine(root,"missing.atedata");
        DataExport.SaveAs(root,batch.Id,missing,default).GetAwaiter().GetResult();
        using (var saved = new PortableData(missing))
        {
            var item = saved.Stations.Single(s => s.Summary.Station == "D");
            Check(item.Log.Source == Coverage.Missing && !item.Log.Complete && saved.Load(item.Series.Single(s => s.Key=="item/test")).Count == 2,"missing journal != zero events");
        }
        using var app = new PcsWorkspace(root);
        var desk = app.Desk;
        var projectName = desk.Shell.Find<TextBox>("ProjectName");
        projectName.Text = "Uncommitted";
        var existing = desk.Project;
        desk.ChooseData = () => [copy,history];
        desk.OpenData();
        Check(desk.DataPending.Wait(10000), "opening analysis");
        app.Ui.WaitForIdle();
        Check(desk.AnalysisView?.Selected?.Count > 0, "analysis first screen " + desk.Status);
        desk.CloseData();
        Check(ReferenceEquals(desk.Project,existing) && projectName.Text=="Uncommitted","draft preserved");
        Console.WriteLine("Portable four-station sweep, receipts, logs and offline replay passed.");
        RepeatedPcsData(Path.Combine(root, "repeated-pcs"));
    }
}
