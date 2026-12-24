using System.Diagnostics;
using Ate;
using Ate.Runner;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static partial class ManagedChecks
{
    internal static void Review(string root, string output, string[] args)
    {
        string work = Directory.CreateDirectory(Path.Combine(root, "author")).FullName;
        Publisher.WritePackage(Publisher.FreezeManaged("MySweep", 1, Templates.Managed(), default),
            Path.Combine(work, "MySweep-v1.atepkg"));
        CheckRunner(root, work, output, args);
        StationChecks.CheckHandoff(root);
    }

    private static void CheckRunner(string root, string work, string output, string[] args)
    {
        var storage = Path.Combine(root, "managed-runner");
        string first = Path.Combine(root, "MySweep-v1.atepkg"), other = Path.Combine(root, "MySweep-v2.atepkg");
        File.Move(Path.Combine(work, Path.GetFileName(first)), first);
        var frozen = RunPackage.Open(first);
        var original = frozen.Release.Source;
        var lab = LabPlan.Parse(original.Lab!) with { FaultStation = "D", UnseatedStation = "C" };
        Publisher.WritePackage(Publisher.FreezeManaged(frozen.Name, 2, original with { Lab = lab.Text() }, default), other);
        var faults = RunPackage.Open(other);
        if (args.Contains("--runner-review") && args.Contains("--sample"))
        {
            string demo = Path.Combine(output, "MySweep-v2.atepkg");
            if (!File.Exists(demo)) File.Copy(other, demo);
            Check(RunPackage.Open(demo).PackageId == faults.PackageId, "different review example already exists");
        }
        Directory.Delete(work, recursive: true);

        using var instance = new RunnerInstance(storage);
        RunnerHost host = null!;
        RunnerModel model = null!;
        RunnerWindow view = null!;
        using var session = TestSession.Start("C# Runner", () =>
        {
            var queue = Application.Current!.Dispatcher;
            host = new(instance, action => queue.TryPost(action), null, "desktop");
            model = new(host.Bench);
            view = new(model);
            return view.Root;
        }, 1280, 720, backend: args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen,
            initialize: app => app.Theme = RunnerTheme.Value);
        using var lifetime = host;
        using var controls = view;
        using var bindings = new RunnerBindings(session.Window, view, host);
        session.WaitForIdle();
        void Capture(string name)
        {
            if (!args.Contains("--capture")) return;
            var size = session.Window.PixelSize;
            using var file = File.Create(Path.Combine(output, "runner-" + name + ".png"));
            PngImage.Write(file, (int)size.Width, (int)size.Height, session.Screenshot());
        }
        Capture("welcome");
        Check(host.Access.Endpoint == null && view.Find<Border>("Welcome").IsEffectivelyVisible, "clean start");
        var grid = view.Find<DataGrid<int>>("ReviewGrid");
        var transcript = view.Find<TextBox>("Transcript");
        string Field(string key) => view.Find<TextBlock>(key).Text;
        void Select(string id)
        {
            var button = bindings.Cards[id].Pick;
            var area = button.WindowBounds;
            Check(button.IsEffectivelyEnabled && area.Height >= 44 && area.Width >= 44, "station target " + area);
            session.ClickAt(area.X + area.Width / 2, area.Y + area.Height / 2);
            session.WaitForIdle();
            Check(model.Selected == id && bindings.VisibleLines.Count > 0 &&
                bindings.VisibleLines.All(r => r.Station == id), "station filter " + id);
        }
        void Layout(int width, int height)
        {
            session.Window.RequestResize(width, height);
            session.WaitForIdle();
            var table = grid.WindowBounds;
            var card = bindings.Cards["D"].WindowBounds;
            var next = view.Find<Button>("NextKey").WindowBounds;
            Check(grid.IsEffectivelyVisible && table.Height >= grid.HeaderHeight + 2 * grid.ItemHeight &&
                card.Right < table.X && card.Bottom <= view.Find<ScrollViewer>("StationScroll").WindowBounds.Bottom + 1 &&
                grid.ColumnDefinitions!.Sum(c => c.Width) <= table.Width &&
                table.Bottom <= next.Y && next.Bottom <= height && next.Right <= width &&
                view.Find<TextBlock>("PackageInfo").WindowBounds.Right <= view.Find<Grid>("Summary").WindowBounds.X &&
                view.Find<Grid>("Summary").WindowBounds.Right < view.Find<Button>("SettingsKey").WindowBounds.X,
                $"review layout {width}x{height}: {table} {card} {next}");
        }
        void Click(string name)
        {
            var button = view.Find<Button>(name);
            var b = button.WindowBounds;
            Check(button.IsEffectivelyVisible && button.IsEffectivelyEnabled && b.Width >= 44 && b.Height >= 44, name);
            session.ClickAt(b.X + b.Width / 2, b.Y + b.Height / 2);
            session.WaitForIdle();
        }

        foreach (var (path, package) in new[] { (other, faults), (first, frozen) })
        {
            model.SelectPackage = () => path;
            Click("BrowseKey");
            Check(model.Loaded && !model.Running && !model.CanReport && model.Package?.PackageId == package.PackageId &&
                model.Details.Contains("C# / DC/1") && (path == first || !Directory.Exists(storage)), "load only " + model.Status);
            File.Delete(path);
            if (path == other)
            {
                Capture("scan");
                var preview = view.Find<Border>("PlanPreview");
                Check(preview.IsEffectivelyVisible && preview.Child is Panel content &&
                    content.Children.Last() is Border { Child: TextBlock warning } &&
                    warning.Text.Contains("工位 C 工装未就位") && warning.Text.Contains("工位 D 电压偏低") &&
                    !model.Running, "frozen simulation fault settings");
                Click("PlanKey");
                Check(view.Find<TextBlock>("FlowText").IsEffectivelyVisible && Field("FlowText") == model.Details,
                    "full configuration");
                Click("PlanKey");
                Check(view.Find<Border>("PlanPreview").IsEffectivelyVisible && !Directory.Exists(storage),
                    "preview cannot start a test");
            }
            foreach (string id in model.ScanOrder)
            {
                var input = bindings.Input(id);
                input.Context!.TryFocus(input);
                Check(input.InsertText($"CS-{package.Version}-{id}"), "scan " + id);
                session.PressKey(Key.Enter);
                session.WaitForIdle();
            }
            Check(!model.Running && !model.Finished, "scanning must not start a C# run");
            Click("StartKey");
            Check(model.Running && !model.CanChange, "package not pinned");
            model.Load(first);
            var timer = Stopwatch.StartNew();
            while (model.Running && timer.Elapsed.TotalSeconds < 25) session.Pump(5);
            session.WaitForIdle();
            Check(model.Finished && model.CanReport && model.Package?.PackageId == package.PackageId, model.Status);
            foreach (string id in model.Ids)
            {
                string expected = path == other ? id switch { "C" => "异常", "D" => "超限", _ => "合格" } : "合格";
                Check(model[id].State.StartsWith(expected + " ", StringComparison.Ordinal) &&
                    model[id].Serial == $"CS-{package.Version}-{id}", id + " " + model[id].State);
            }
            if (path == other)
            {
                Check(bindings.VisibleLines.Count == 22 && bindings.VisibleLines[0] is
                    { Station: "C", Status: "异常", IsDiagnostic: true, Item: "模拟工装未就位。", Reading: "", Rule: "" } &&
                    bindings.VisibleLines[1] is { Station: "D", Status: "超限", Reading: "4.74 V", Rule: "[4.95, 5.05] V",
                        Deviation: "低于下限 210 mV", Load: "0 A" } &&
                    bindings.VisibleLines.Skip(2).All(r => !r.Attention) &&
                    grid.SelectedIndex == 0 && Field("Identity").Contains("CS-2-C") &&
                    Field("Explanation").Contains("模拟工装未就位"), "prioritize the fault and out-of-range reading");
                Check(Enumerable.Range(0, 4).Select(i => view.Find<Border>("Count" + i).AccessibleName)
                    .SequenceEqual(["已结束 4 / 4", "合格 2", "超限 1", "异常 1    已取消 0    待复核 0"]), "station counts");
                Layout(1280, 720);
                Capture("batch");
                Click("IssueKey");
                Check(bindings.VisibleLines.Count == 2 && bindings.VisibleLines.All(r => r.Attention), "filter");
                Check(session.Window.Context.TryFocus(grid), "focus readings");
                session.PressKey(Key.Down);
                session.WaitForIdle();
                Check(grid.SelectedIndex == 1 && Field("Identity").Contains("CS-2-D") &&
                    Field("Explanation").Contains("低于下限 210 mV"), "selected limits " + Field("Explanation"));
                Click("MonitorKey");
                Check(model.Monitoring && Field("MonitorTitle").Contains("CS-2-D"), "monitor ignored the selected batch row");
                Click("MonitorKey");
                Check(grid.SelectedIndex == 1 && bindings.VisibleLines.Count == 2 && session.Window.Context.TryFocus(grid),
                    "return from monitor lost the selection or filter");
                session.PressKey(Key.Enter);
                session.WaitForIdle();
                Check(bindings.VisibleLines.Count == 3 && bindings.VisibleLines.All(r => r.Station == "D") &&
                    model.Selected == "D" && model.Finished, "activate D, show its complete results");
                Click("MonitorKey");
                Check(model.Monitoring && Field("MonitorTitle").Contains("CS-2-D"), "monitor opened on the wrong station");
                Click("MonitorKey");
                Check(grid.IsEffectivelyVisible && bindings.VisibleLines.Count == 3, "preserve D on return");
                Capture("station");
                Click("RecordKey");
                Check(transcript.IsEffectivelyVisible && transcript.IsReadOnly && transcript.Text == model.Details &&
                    transcript.Text.Contains("CS-2-A") && transcript.Text.Contains("模拟工装未就位"), "full record");
                session.PressKey(Key.Escape);
                session.WaitForIdle();
                Check(!transcript.Visible && session.Window.Context.FocusedControl == grid &&
                    bindings.VisibleLines.Count == 3, "restore grid after Esc");
                Select("A");
                Check(bindings.VisibleLines.Count == 9 && bindings.VisibleLines.Where(r => r.ShortItem == "输出电压")
                    .Select(r => (r.Load, r.Reading)).SequenceEqual([("0 A", "4.99 V"), ("500 mA", "4.975 V"), ("1 A", "4.96 V")]) &&
                    !view.Find<Button>("IssueKey").Visible, "repeated labels under distinct loads");
                Select("C");
                Check(bindings.VisibleLines.Count == 1 && Field("Identity").Contains("0 项读数"), "fault is not a measurement");
                Click("AllKey");
                Layout(800, 480);
                Capture("batch-small");
                Select("D");
                Click("IssueKey");
                Check(bindings.VisibleLines.Count == 1 && Field("Identity").Contains("CS-2-D"), "compact station issues");
                Click("AllKey");
                Layout(1024, 600);
                Layout(1080, 680);
                Layout(1920, 1080);
                Capture("batch-hd");
                Layout(1280, 720);
                Check(bindings.VisibleLines.Count == 22 && !view.Find<Button>("AllKey").Visible &&
                    model.Package?.PackageId == faults.PackageId, "clear all filters");
                Click("RecordKey");
            }
            else
            {
                Check(bindings.VisibleLines.Count == 36 && bindings.VisibleLines.All(r =>
                    r.Status == "合格" && !r.IsDiagnostic && r.Serial.StartsWith("CS-1-")) &&
                    !view.Find<Button>("IssueKey").Visible, "old issues leaked to the passing batch");
                Capture("passed");
            }
            Click("NextKey");
            Check(!model.Finished && !model.CanReport && model.Details.Contains("C# / DC/1") &&
                model.Ids.All(id => model[id].State == "等待" && model[id].Serial == "" && model[id].Result == null &&
                    bindings.Input(id).IsEffectivelyVisible) && !transcript.Visible && transcript.Text.Length == 0 &&
                !grid.IsEffectivelyVisible && bindings.VisibleLines.Count == 0 && Field("Identity") == "" &&
                Field("Explanation") == "" && !host.Ledger.HasPending, "stale batch");
        }
        var archive = new RunArchive(storage);
        var rows = archive.SearchAsync("CS-").GetAwaiter().GetResult().Rows;
        Check(rows.Length == 8, "C# archive size");
        foreach (var row in rows)
        {
            var record = archive.ReadAsync(row.Key).GetAwaiter().GetResult();
            var package = row.Serial.StartsWith("CS-1-") ? frozen : faults;
            Check(record.FilesVerified && record.ReportVerified && record.Run.PlanVersion == package.Version &&
                record.Run.Inputs["packageId"].Text == package.PackageId &&
                record.Run.Inputs["managedImageHash"].Text == package.Release.ImageHash, "package evidence " + row.Serial);
            Check(record.Run.State == (row.Serial == "CS-2-C" ? TestRunState.Error : TestRunState.Completed), row.Serial);
            Check(record.Run.Verdict == (row.Serial switch
            {
                "CS-2-C" => TestVerdict.Indeterminate, "CS-2-D" => TestVerdict.Fail, _ => TestVerdict.Pass
            }), "station verdict " + row.Serial);
        }
        Console.WriteLine("C# Runner UI: separate load, scan, version pinning, pass, fail, fault, rollback and 8 reports verified.");
    }
}
