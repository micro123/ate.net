using System.Diagnostics;
using Ate;
using Ate.Views;
using Ate.Runner;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.TestEngine;

internal static class ProductChecks
{
    private static void VerifyPublishedRunner(string root, string package)
    {
        var folder = Path.GetFullPath("build/managed/publish/Ate.Runner/release");
        var deps = File.ReadAllText(Path.Combine(folder, "Ate.Runner.deps.json"));
        foreach (var forbidden in new[] { "Ate.Studio", "Ate.Checks", "Ate.Desktop", "SimpleSharp.Gui.Charts", "SimpleSharp.Gui.Automation" })
            Check(!deps.Contains(forbidden, StringComparison.OrdinalIgnoreCase) &&
                !Directory.EnumerateFiles(folder, forbidden + ".*", SearchOption.AllDirectories).Any(), forbidden);
        Check(!Directory.EnumerateFiles(folder, "*.js", SearchOption.AllDirectories).Any(), "IDE templates in distribution");
        void Execute(string path, string destination, int expected)
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(folder, "Ate.Runner.exe"))
            {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "--run", path, destination, "UNIT-A", "UNIT-B", "UNIT-C", "UNIT-D" }
            }) ?? throw new IOException("Runner failed to start");
            process.WaitForExit();
            Check(process.ExitCode == expected, $"Runner returned {process.ExitCode}, expected {expected}");
        }
        var rejected = Path.Combine(root, "rejected");
        Execute(Path.Combine(root, "invalid.atepkg"), rejected, 2);
        Check(!Directory.Exists(rejected), "invalid package started a batch");
        var storage = Path.Combine(root, "published-run");
        Execute(package, storage, 1);
        var archive = new RunArchive(storage);
        var records = archive.SearchAsync("UNIT-").GetAwaiter().GetResult().Rows;
        Check(records.Length == 4, "published Runner results");
        foreach (var row in records)
        {
            var entry = archive.ReadAsync(row.Key).GetAwaiter().GetResult();
            Check(entry.ReportVerified && entry.Trace?.Samples.Length == 128 && row.Complete &&
                row.Verdict == (row.Station == "D" ? TestVerdict.Fail : TestVerdict.Pass), row.Serial);
        }
        Console.WriteLine("Published Runner process: dependencies, rejection and evidence verified.");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run(string root, string output, string[] args)
    {
        string studio = Path.Combine(root, "studio");
        string runtime = Path.Combine(root, "runner");
        string package = Path.Combine(root, "product.atepkg");
        var backend = args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen;
        int touch = 0;
        void Click(TestSession session, DslComponent page, string name)
        {
            var rect = page.Find<Button>(name).WindowBounds;
            Check(rect.Width > 0 && rect.Height > 0, name + " " + rect);
            var x = rect.X + rect.Width / 2;
            var y = rect.Y + rect.Height / 2;
            session.Touch(++touch, TouchPhase.Down, new(x, y));
            session.Touch(touch, TouchPhase.Up, new(x, y));
            session.WaitForIdle();
        }
        void Wait(TestSession session, Func<bool> pending)
        {
            var timer = Stopwatch.StartNew();
            while (pending() && timer.Elapsed.TotalSeconds < 45) session.Pump(5);
            session.WaitForIdle();
            Check(!pending(), "Timed out");
        }
        void Capture(TestSession session, string file)
        {
            if (!args.Contains("--capture")) return;
            var pixels = session.Window.PixelSize;
            using var stream = File.Create(Path.Combine(output, file + ".png"));
            PngImage.Write(stream, (int)pixels.Width, (int)pixels.Height, session.Screenshot());
        }
        ConsoleViewModel project = null!;
        StudioShell shell = null!;
        using (var session = TestSession.Start("ATE.NET Studio", () =>
        {
            project = new(studio, Application.Current!.Dispatcher);
            shell = new(project);
            return shell.Root;
        }, 1280, 720, backend: backend, initialize: app => app.Theme = ConsoleBindings.StudioTheme()))
        {
            using var docking = new StudioDock(shell, session.Window);
            project.ChoosePackagePath = _ => package;
            project.OpenStudio(laboratory: true);
            session.WaitForIdle();
            var workspace = shell.Find<DockLayout>("Workspace").Workspace;
            Check(workspace.Items.Count == 9 && shell.Find<Toolbar>("MainTools").Commands.Count > 8, "dock layout");
            var driver = shell.Find<TextBox>("Source0");
            var before = driver.Text;
            driver.Text = before + "// unsaved";
            Check(project.ScriptDirty && project.ScriptSource == driver.Text, "editor draft");
            Click(session, shell, "UndoKey");
            Check(!project.ScriptDirty && driver.Text == before, "editor undo");
            driver.Select(0, 8);
            Check(workspace.Split("items.js", "documents", DockSide.Right).Succeeded, "split editor");
            session.WaitForIdle();
            Check(driver.SelectionLength == 8 && driver.Text == before, "selection across split");
            Check(workspace.Unpin("explorer", DockSide.Left).Succeeded, "auto-hide");
            docking.Save(true);
            Check(File.Exists(project.LayoutPath), project.ScriptStatus);
            Check(workspace.ResetAsync().GetAwaiter().GetResult().Succeeded, "reset");
            docking.Restore();
            session.WaitForIdle();
            Check(workspace.Snapshot.AutoHidden.Any(i => i.ItemId == "explorer"), "persisted sidebar");
            Check(workspace.Pin("explorer").Succeeded, "pin");
            Check(workspace.Float("output").Succeeded && workspace.Snapshot.FloatingWindows.Length == 1, "float output");
            session.WaitForIdle();
            Check(workspace.DockBack("output").Succeeded && workspace.Snapshot.FloatingWindows.Length == 0, "dock back");
            Check(workspace.HideAsync("versions").GetAwaiter().GetResult().Succeeded, "hide versions");
            Check(workspace.Show("versions").Succeeded, "show versions");
            Check(workspace.ResetAsync().GetAwaiter().GetResult().Succeeded, "reset");
            session.WaitForIdle();
            var tree = shell.Find<TreeView<int>>("Explorer");
            tree.SelectedKey = 3;
            Check(project.ScriptSource.Contains("recipe()"), project.ScriptStatus);
            tree.SelectedKey = 1;
            session.WaitForIdle();
            Click(session, shell, "RouteKey");
            var inspector = shell.Find<ComponentHost>("Inspector").MountedComponent!;
            Click(session, inspector, "NextKey");
            Check(project.RouteDriver == "measure" && project.RouteChannel == "OUT", project.RouteTitle);
            project.RouteChannel = "";
            Click(session, inspector, "ApplyKey");
            Check(!project.ScriptDirty && project.ScriptStatus.Contains("路由"), project.ScriptStatus);
            project.RouteChannel = "IN";
            Click(session, inspector, "ApplyKey");
            Check(project.ScriptDirty && project.LabInfo.Contains("measure / IN"), project.LabInfo);
            Capture(session, "routing");
            Click(session, inspector, "CloseKey");
            Click(session, shell, "UndoKey");
            Check(!project.ScriptDirty && project.LabInfo.Contains("measure / OUT"), "undo route");
            Click(session, shell, "DebugKey");
            Wait(session, () => project.Busy && !project.ScriptPaused);
            Check(project.ScriptPaused && project.ScriptOutput.Contains("amps"), project.ScriptOutput);
            Capture(session, "studio-ide");
            Click(session, shell, "StopKey");
            Wait(session, () => project.Busy);
            Click(session, shell, "PublishKey");
            Wait(session, () => project.Busy);
            Check(project.HasScriptVersion, project.ScriptStatus + project.ScriptOutput);
            Click(session, shell, "ExportKey");
            Check(File.Exists(package), project.ScriptStatus);
            project.ScriptSource = "throw new Error('draft')";
            Check(project.ScriptDirty, "immutable release");
            project.ShutdownAsync().GetAwaiter().GetResult();
            shell.Dispose();
        }
        // Runner has no access to the authoring folder or the release catalog.
        Directory.Delete(studio, recursive: true);
        var image = RunPackage.Open(package);
        Check(image.Release is { Version: 1, Name: "VirtualLab" }, "release metadata");
        var original = File.ReadAllText(package);
        foreach (var malformed in new[] { "{}", original.Replace("Simulation/1","Simulation/9"),
            original.Replace("VirtualLab","Changed"), original.Replace("Fixture not seated","Changed") })
        {
            var bad = Path.Combine(root, "invalid.atepkg");
            File.WriteAllText(bad, malformed);
            try { RunPackage.Open(bad); throw new Exception("accepted modified package"); }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { }
        }
        RunnerModel model = null!;
        RunnerWindow view = null!;
        using (var session = TestSession.Start("ATE.NET Runner", () =>
        {
            model = new(Application.Current!.Dispatcher, runtime);
            view = new(model);
            return view.Root;
        }, 1080, 680, backend: backend, initialize: app => app.Theme = RunnerTheme.Value))
        {
            model.SelectPackage = () => package;
            session.WaitForIdle();
            Click(session, view, "BrowseKey");
            Check(model.Loaded && !Directory.Exists(runtime), model.Status);
            model.SerialA = model.SerialB = "SN1";
            model.SerialC = "SN3";
            model.SerialD = "SN4";
            Click(session, view, "StartKey");
            Check(!model.Running && !Directory.Exists(runtime), "duplicate serial");
            model.SerialB = "SN2";
            Click(session, view, "StartKey");
            Wait(session, () => model.Running);
            Check(model.StateA.Contains("合格") && model.StateD.Contains("超限") && model.CanReport, model.Status + model.Details);
            Check(model.Finished && model.SerialD == "SN4", "keep serials with results");
            Capture(session, "runner");
            Click(session, view, "NextKey");
            Check(!model.Finished && model.SerialD == "" && model.StateA == "等待", "next batch");
            Click(session, view, "StartKey");
            Check(!model.Running, "empty batch");
            model.Load(Path.Combine(root, "invalid.atepkg"));
            Check(!model.Loaded && !model.CanReport, "stale release");
            view.Dispose();
        }
        var archive = new RunArchive(runtime);
        var rows = archive.SearchAsync("VirtualLab").GetAwaiter().GetResult().Rows;
        Check(rows.Length == 4 && rows.Count(r => r.Verdict == TestVerdict.Pass) == 3, "runner archive");
        foreach (var row in rows)
        {
            var record = archive.ReadAsync(row.Key).GetAwaiter().GetResult();
            Check(record.ReportVerified && record.Trace?.Samples.Length == 128 &&
                record.Run.Inputs["sourceHash"].Text == image.Release.Digest, "package evidence");
        }
        if (args.Contains("--published")) VerifyPublishedRunner(root, package);
        if (args.Contains("--sample")) File.Copy(package, Path.Combine(output, "VirtualLab-v1.atepkg"), true);
        Console.WriteLine("Studio publish and export -> standalone Runner: 3 pass, 1 expected fail, 4 reports and traces verified.");
    }
}
