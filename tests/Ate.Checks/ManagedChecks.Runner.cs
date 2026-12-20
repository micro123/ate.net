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
        Directory.Delete(work, recursive: true);

        RunnerModel model = null!;
        RunnerWindow view = null!;
        using var session = TestSession.Start("C# Runner", () =>
        {
            model = new(Application.Current!.Dispatcher, storage);
            view = new(model);
            return view.Root;
        }, 1280, 720, backend: args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen,
            initialize: app => app.Theme = RunnerTheme.Value);
        using var controls = view;
        using var bindings = new RunnerBindings(session.Window, view);
        session.WaitForIdle();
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
            if (args.Contains("--capture") && path == other)
            {
                var size = session.Window.PixelSize;
                using var file = File.Create(Path.Combine(output, "managed-runner.png"));
                PngImage.Write(file, (int)size.Width, (int)size.Height, session.Screenshot());
            }
            Click("NextKey");
            Check(!model.Finished && !model.CanReport && model.Details.Contains("C# / DC/1") &&
                model.Ids.All(id => model[id].State == "等待" && model[id].Serial == ""), "stale batch");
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
