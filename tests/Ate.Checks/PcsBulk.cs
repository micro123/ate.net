using Ate;
using Ate.Controls;
using Ate.Visual;
using SimpleSharp.Gui;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using SimpleSharp.Gui.Controls;

internal static partial class VisualChecks
{
    private static void PcsBulk(string root)
    {
        string path = Path.Combine(root,"complete.atevis");
        PcsExamples.Complete().Save(path);
        var initial = VisualProject.Read(path).Pcs!;
        Check(initial.Cases.Length == 398, "default B2 case count");
        Check(initial.Prepare(34) is { Expected:6,Recorded:0,NeedsData:true } &&
            initial.Prepare(51) is { Expected:0,Verified:0,Checks:3 }, "prepare default project");
        Check(initial.SuggestedRoles(Enumerable.Range(1,60)).All(PcsInstrument.Roles.Contains) &&
            initial.SuggestedRoles([34]).Contains("功率分析仪"),"registered role names");
        Check(!(initial with { Session = new() {PublicGrid=true} }).SuggestedRoles([34]).Contains("电网模拟装置"),
            "public grid alternative");
        var partial = initial.SimulateMissing(34);
        var example = partial.Cases.First(c => c.Item == 34);
        Check(partial.Prepare(34) is {Recorded:6, NeedsData:false,Sources:["仿真"]} &&
            (partial with { Cases = [..partial.Cases, example with {Id="extra",Capture=null}] }).Prepare(34)
            is { Recorded:5,Conflict:1 }, "duplicate and unique recordings");
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var refreshed = initial.UpdatePresets(initial with { Category = "A1", RatedV = 400, MinDcV = 550 });
            refreshed.Validate();
            foreach (var group in refreshed.Cases.GroupBy(c => c.Item))
                Check(group.Select(c => c.Fingerprint(refreshed)).SequenceEqual(
                    refreshed.Preset(group.Key).Select(c => c.Fingerprint(refreshed))), "refresh after reopening " + group.Key);
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Check(refreshed.AddPreset(27).AddPreset(31).AddPreset(32).Cases.Length == refreshed.Cases.Length,
                "portable mode labels");
        }
        finally { CultureInfo.CurrentCulture = before; }
        var special = initial with { Cases = initial.Cases.Select(c => c.Id == "T34-01" ? c with { Mode = "自定义" } : c).ToArray() };
        var changed = special.UpdatePresets(special with { MinDcV = 550 });
        Check(changed.Cases.Where(c => c.Item == 34).SequenceEqual(special.Cases.Where(c => c.Item == 34)) &&
            changed.Cases.Any(c => c.Item == 35 && c.DcV == 550), "preserve edited group");
        using var cts = new CancellationTokenSource();
        try { initial.SimulateMissing(34,cts.Token,_ => cts.Cancel()); throw new Exception("cancellation expected"); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        var once = initial.SimulateMissing(34);
        var noise = initial.SimulateMissing(36).Cases.First(c => c.Item == 36);
        var samples = Directory.CreateDirectory(Path.Combine(root,"batch")).FullName;
        string[] files = once.Cases.Where(c => c.Item == 34).Append(noise).Select(c =>
        {
            string file = Path.Combine(samples,c.Id + ".csv");
            PcsCsv.Export(file,c);
            return file;
        }).ToArray();
        var batch = PcsCsv.ImportBatch(initial,[34,36],files);
        Check(batch.Cases.Count(c => c.Capture?.Source == "文件回放") == 7 &&
            batch.Cases.First(c => c.Id == noise.Id).Capture?.Checksum == noise.Capture?.Checksum, "batch time + spectrum");
        Reject(() => PcsCsv.ImportBatch(batch,[34,36],files));
        Reject(() => PcsCsv.ImportBatch(initial,[34,36],[files[0],files[0]]));
        Reject(() => PcsCsv.ImportBatch(initial,[35],files));
        Reject(() => PcsCsv.ImportBatch(initial,[34],["unused.csv"]));
        File.WriteAllText(files[^1],"index,Noise,Background\n1,1,1\n2,2,2\n3,3,3\n4,4,4\n");
        Reject(() => PcsCsv.ImportBatch(initial,[34,36],files));
        File.WriteAllText(files[^1],"index,Noise,Other\n0,1,1\n");
        Reject(() => PcsCsv.ImportBatch(initial,[36],[files[^1]]));
        var again = once.SimulateMissing(34,progress: _ => throw new Exception("filled twice"));
        Check(once.Cases.SequenceEqual(again.Cases) && initial.Cases.All(c => c.Capture == null), "non destructive fill");
    }

    private static void PcsBulkUi(PcsWorkspace app, string root, string[] args)
    {
        var desk = app.Desk;
        app.Button("New");
        app.Page("检测方案");
        app.Choose("Board","PCS · 完整检测方案");
        var initial = desk.Project;
        Check(initial.Blocks.Length == 60 && initial.Pcs?.Cases.Length == 398, "select full project " + desk.Status);
        string zip = Path.Combine(root,"templates.zip");
        desk.ChooseCsvTemplates = () => zip;
        app.Choose("Tools","导出工况模板 ZIP");
        using (var archive = ZipFile.OpenRead(zip))
        {
            using var manifest = JsonDocument.Parse(archive.GetEntry("manifest.json")!.Open());
            var entries = manifest.RootElement.GetProperty("Cases");
            var first = entries.EnumerateArray().Single(e => e.GetProperty("File").GetString() == "T34-01.csv");
            using var header = new StreamReader(archive.GetEntry("T34-01.csv")!.Open());
            Check(archive.Entries.Count == 399 && entries.GetArrayLength() == 398 &&
                first.GetProperty("Channels").GetProperty("Pdc").GetString() == "kW" &&
                first.GetProperty("Count").GetInt32() == 3000 && header.ReadLine() == "time_ms,Pdc,Pac,Paux", "templates");
        }
        string[] files = Directory.GetFiles(Path.Combine(root,"batch"),"*.csv").Order().ToArray();
        void Load(string[] selection)
        {
            desk.ChooseRecordings = () => selection;
            app.Choose("Tools","批量导入 CSV");
            Check(desk.Pending.Wait(15000),"batch import");
            app.Ui.WaitForIdle();
        }
        Load(files);
        Check(desk.Project == initial && desk.Status.Contains("T36-01"), "reject whole set " + desk.Status);
        desk.Log.ClearLog();
        Load(files[..6]);
        Check(desk.Project.Pcs!.Cases.Count(c => c.Capture?.Source == "文件回放") == 6, "import batch " + desk.Status);
        app.Button("Undo");
        Check(desk.Project == initial,"undo imported batch");
        app.Section("准备清单");
        var rows = app.Panel("Board").Children.OfType<Grid>().ToArray();
        var filter = rows.SelectMany(g => g.Children).OfType<ComboBox>().Single();
        var query = rows.SelectMany(g => g.Children).OfType<TextBox>().Single();
        filter.SelectedIndex = 1;
        query.Text = "效率";
        app.Ui.WaitForIdle();
        Check(rows.Where(g => g.Visible).Select(g => g.Children[0]).OfType<Button>().Single().Text.Contains("效率"),
            "filter missing cases");
        query.Text = "";
        filter.SelectedIndex = 5;
        app.Ui.WaitForIdle();
        Check(rows.Count(g => g.Visible && g.Children[0] is Button) == 20, "special measurement targets");
        if (args.Contains("--capture")) app.Capture("pcs-ready");
        app.Choose("Inspector","登记  功率分析仪");
        Check(app.Panel("Inspector").Children.OfType<ComboBox>().Single().SelectedItem?.ToString() == "功率分析仪",
            "prepare equipment link");
        app.Section("项目清单");
        app.Choose("Tools","仿真所选缺失工况");
        app.Button("Stop");
        Check(desk.Pending.Wait(30000),"cancel simulation");
        app.Ui.WaitForIdle();
        Check(!desk.Busy && desk.Project == initial && desk.Status.Contains("取消"), "no partial results " + desk.Status);
        app.Choose("Tools","仿真所选缺失工况");
        Check(desk.Pending.Wait(60000),"full simulation");
        app.Ui.WaitForIdle();
        Check(!desk.Busy && desk.Project.Pcs!.Cases.Length == 418 && desk.Project.Pcs.Cases.All(c => c.Capture != null),
            "full simulation " + desk.Status);
        app.Button("Undo");
        Check(desk.Project == initial, "undo batch");
        app.Button("Redo");
        CheckPlanUi(app);
        app.Button("Run");
        Check(desk.Pending.Wait(90000),"full recalc");
        app.Ui.WaitForIdle();
        Check(!desk.Busy && desk.Status.Contains("待复核"), "full recalc " + desk.Status);
        Check(desk.Log.Lines.Count > 2000 && desk.Log.Lines.Any(l => l.Step?.Id == "pcs1") &&
            desk.Log.Lines.Any(l => l.Step?.Id == "pcs60"), "all clause results in log");
        var search = desk.Shell.Find<TextBox>("LogSearch");
        search.Text = "PCS60";
        var level = desk.Shell.Find<ComboBox>("LogLevel");
        level.SelectedIndex = 13;
        Check(desk.Log.ItemCount > 0 && desk.Log.ItemCount == desk.Log.Lines.Count(l => l.Level == "待复核" &&
            l.Step?.Id == "pcs60"), "search clause and level");
        desk.Log.ResetFilters();
        app.Page("数值监视");
        var monitor = (MonitorView)app.View("Board").Content!;
        var table = monitor.Channels;
        int last = table.ItemCount - 1;
        Check(last >= 1000, $"full plan has {table.ItemCount} numeric results");
        if (monitor.SwitchPane.Visible) app.Click(monitor.SwitchPane);
        table.ScrollIntoView(last);
        app.Ui.WaitForIdle();
        app.Click(table.GetRealizedItem(last)!);
        Check(table.SelectedIndex == last && monitor.Selected?.Key == table.SelectedKey &&
            monitor.Selected?.Invocation(0) != null, "last numeric result in full plan");
        Console.WriteLine($"Full plan monitor verified {table.ItemCount} numeric results and last step link");
        app.Page("报告");
        if (args.Contains("--capture")) app.Capture("pcs-full");
        string launch = Path.Combine(root,"start.atevis");
        PcsExamples.Power().Save(launch);
        var original = File.ReadAllBytes(launch);
        desk.OpenInitialProject(launch);
        app.Ui.WaitForIdle();
        Check(desk.Page == "检测方案" && app.Panel("Board").Children.OfType<TextBlock>().First().Text == "检测准备清单"
            && desk.Log.Lines.Count == 0 && !desk.Busy && original.SequenceEqual(File.ReadAllBytes(launch)), "open without execution");
        var changed = PcsExamples.Control();
        changed.Save(launch);
        app.Button("Publish");
        WaitForPlan(desk,app.Ui);
        Check(desk.LastPackage == null && desk.Status.Contains("外部修改") &&
            VisualProject.Read(launch).Digest() == changed.Digest(), "protect externally changed project " + desk.Status);
    }

    private static void CheckPlanUi(PcsWorkspace app)
    {
        var desk = app.Desk;
        var snapshot = desk.Project;
        void CancelAtFirstRecord(string command)
        {
            // Pause the worker after its first progress post so the race does not depend on machine speed.
            using var first = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            app.Dispatcher.AfterWorkerPost = () =>
            {
                first.Set();
                Check(resume.Wait(10000), "worker held too long");
            };
            try
            {
                app.Button(command);
                Check(first.Wait(5000), "missing background progress " + desk.Status);
                app.Ui.WaitForIdle();
                Check(desk.Busy && desk.Status.Contains("1 / 418 组") && desk.Shell.Find<Button>("Stop").IsEnabled &&
                    !desk.Shell.Find<Button>("Pause").IsEnabled && !desk.Shell.Find<MenuItem>("CheckMenu").IsEnabled &&
                    !desk.Shell.Find<Button>("Publish").IsEnabled, "checking remains interruptible " + desk.Status);
                var work = desk.Pending;
                app.Ui.PressKey(Key.F6);
                app.Ui.PressKey(Key.F8);
                Check(desk.Pending == work && !desk.Paused, "no second check or debugger pause during validation");
                app.Button("Stop");
            }
            finally
            {
                app.Dispatcher.AfterWorkerPost = null;
                resume.Set();
                WaitForPlan(desk,app.Ui);
            }
        }
        CancelAtFirstRecord("Check");
        Check(desk.Status.Contains("已取消检查") && desk.Project == snapshot, "cancel check " + desk.Status);
        app.Ui.PressKey(Key.F6);
        WaitForPlan(desk,app.Ui);
        Check(desk.Status.Contains("检查通过") && desk.Project == snapshot, "F6 retry " + desk.Status);
        CancelAtFirstRecord("Publish");
        Check(desk.LastPackage == null && desk.Status.Contains("取消发布"), "cancel package " + desk.Status);
        app.Button("Publish");
        WaitForPlan(desk,app.Ui);
        Check(desk.LastPackage != null && RunPackage.Open(desk.LastPackage).Visual!.Digest() == snapshot.Digest(),
            "checked package " + desk.Status);
    }
}
