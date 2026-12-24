using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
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
        var executable = RunnerClient.Published;
        var folder = Path.GetDirectoryName(executable)!;
        using var deps = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "Ate.Runner.deps.json")));
        // The desktop host includes the manual instrument adapters. IDE, authoring
        // and automation assemblies must still be absent even as loose files.
        var runtime = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Ate.Runner", "Ate.Runner.Core", "Ate.Engine", "Ate.Controls", "Ate.Remote",
            "Ate.DeviceRuntime", "Ate.DeviceSdk", "Ate.Instruments", "Ate.Power", "Acornima", "Jint",
            "Ate.Desktop.Instruments", "Ate.Instruments.Fy3900", "Ate.Instruments.Zus",
            "SimpleSharp.Communication.Serial", "System.IO.Ports",
            "SimpleSharp.Core", "SimpleSharp.Values", "SimpleSharp.Communication", "SimpleSharp.Communication.Simulation",
            "SimpleSharp.TestEngine", "SimpleSharp.TestEngine.Communication", "SimpleSharp.TestEngine.Results",
            "SimpleSharp.Data", "SimpleSharp.Data.Analysis", "SimpleSharp.Data.Pipeline",
            "SimpleSharp.Gui", "SimpleSharp.Gui.Platform", "SimpleSharp.Gui.RuntimeDsl", "SimpleSharp.Gui.Measurement"
        };
        var target = deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
        string rid = target.Split('/')[^1];
        if (rid is "linux-x64" or "linux-arm64")
        {
            runtime.Add("runtime.native.System.IO.Ports");
            runtime.Add($"runtime.{rid}.runtime.native.System.IO.Ports");
            Check(File.Exists(Path.Combine(folder, "libSystem.IO.Ports.Native.so")), "Missing native serial transport");
        }
        var libraries = deps.RootElement.GetProperty("libraries").EnumerateObject().Select(p => p.Name.Split('/')[0]).ToArray();
        Check(libraries.Length == runtime.Count && runtime.SetEquals(libraries),
            "Runner dependency mismatch: " + string.Join(", ", libraries.Except(runtime).Concat(runtime.Except(libraries))));
        var graph = deps.RootElement.GetProperty("targets").GetProperty(target);
        foreach (var (owner, dependency) in new[]
        {
            ("Ate.Engine", "Ate.DeviceSdk"),
            ("Ate.Engine", "SimpleSharp.TestEngine.Results"),
            ("Ate.DeviceRuntime", "SimpleSharp.Communication.Simulation"),
            ("Ate.Runner", "Ate.Desktop.Instruments"),
            ("Ate.Desktop.Instruments", "Ate.Instruments.Fy3900"),
            ("Ate.Desktop.Instruments", "Ate.Instruments.Zus"),
            ("SimpleSharp.Communication.Serial", "System.IO.Ports"),
            ("Ate.Controls", "SimpleSharp.Gui.Measurement")
        })
        {
            var node = graph.EnumerateObject().Single(p => p.Name.StartsWith(owner + "/", StringComparison.Ordinal));
            Check(node.Value.GetProperty("dependencies").TryGetProperty(dependency, out var version) &&
                graph.TryGetProperty(dependency + "/" + version.GetString(), out _) && File.Exists(Path.Combine(folder, dependency + ".dll")),
                $"Missing Runner dependency {owner} -> {dependency}");
        }
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("Ate.", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("SimpleSharp.", StringComparison.OrdinalIgnoreCase))
                Check(name == Path.GetFileName(executable) || runtime.Contains(Path.GetFileNameWithoutExtension(name)) ||
                    name is "Ate.Runner.deps.json" or "Ate.Runner.runtimeconfig.json" or "SimpleSharp.Gui.Pinyin-LICENSE.txt", name);
            Check(!name.EndsWith(".js", StringComparison.OrdinalIgnoreCase) &&
                (!name.StartsWith("System.IO.Ports.", StringComparison.OrdinalIgnoreCase) || name == "System.IO.Ports.dll") &&
                !name.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith("ClosedXML.", StringComparison.OrdinalIgnoreCase), name);
        }
        void Execute(string path, string destination, int expected)
        {
            using var process = Process.Start(new ProcessStartInfo(executable)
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
        // Solution builds must resolve the same configuration as project builds,
        // including transitive framework references supplied by the SDK.
        var checks = typeof(ProductChecks).Assembly;
        var configuration = checks.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        foreach (var reference in checks.GetReferencedAssemblies().Where(r => r.Name!.StartsWith("SimpleSharp.", StringComparison.Ordinal)))
        {
            var actual = Assembly.Load(reference).GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
            Check(actual == configuration, $"{reference.Name} is {actual}, expected {configuration}");
        }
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
            Check(workspace.Items.Count >= 13 && workspace.FindItem("@variables") != null && shell.Find<Toolbar>("MainTools").Commands.Count > 8, "dock layout");
            var driver = shell.Find<TextBox>("Source0");
            var before = driver.Text;
            ModuleChecks.Studio(session, shell, name => Click(session, shell, name), name => Capture(session, name));
            EditorChecks.Run(session, shell, name => Click(session, shell, name), name => Capture(session, name));
            driver.Text = before + "// unsaved";
            Check(project.ScriptDirty && project.ScriptSource == driver.Text, "editor draft");
            session.WaitForIdle();
            Check(shell.Find<MenuItem>("SaveMenu").IsEnabled && shell.Find<Button>("SaveKey").IsEnabled, "save shared");
            Check(workspace.FindItem("driver.js")!.Title.EndsWith(" *"), "dirty document tab");
            Check(workspace.CloseAsync("driver.js").Result.Outcome == DockOutcome.Cancelled, "unsaved tab");
            Wait(session, () => docking.ClosePrompt == null);
            session.PressKey(Key.Escape);
            Wait(session, () => docking.ClosePrompt != null);
            Check(project.ScriptDirty && driver.Text.EndsWith("// unsaved"), "draft after cancel");
            Check(session.Window.RequestCloseAsync().Result.Outcome == CloseOutcome.Cancelled, "dirty window exit");
            Wait(session, () => docking.ClosePrompt == null);
            session.PressKey(Key.Escape);
            Wait(session, () => docking.ClosePrompt != null);
            Check(project.ScriptDirty && !session.Window.IsClosed, "window preserved");
            var sourcePath = Path.Combine(studio, "projects", "VirtualLab", "driver.js");
            File.AppendAllText(sourcePath, "// external");
            session.PressKey(Key.W, KeyModifiers.Ctrl);
            Wait(session, () => docking.ClosePrompt == null);
            session.PressKey(Key.Enter);
            Wait(session, () => docking.ClosePrompt != null);
            Check(project.ScriptDirty && project.ScriptStatus.Contains("外部") && !workspace.Snapshot.ClosedItemIds.Contains("driver.js"), project.ScriptStatus);
            File.WriteAllText(sourcePath, before);
            Click(session, shell, "UndoKey");
            Check(!project.ScriptDirty && driver.Text == before, "editor undo");
            Check(!shell.Find<MenuItem>("SaveMenu").IsEnabled && !shell.Find<Button>("SaveKey").IsEnabled, "disabled after undo");
            session.PressKey(Key.X, KeyModifiers.Ctrl | KeyModifiers.Alt);
            session.PressKey(Key.F4);
            session.WaitForIdle();
            Check(shell.Find<Button>("PrimaryToolKey").IsEffectivelyVisible && shell.Find<PropertyGrid>("FileGrid").IsEffectivelyVisible, "tool shortcuts");
            Capture(session, "workspace-tools");
            driver.Select(before.Length, 0);
            Click(session, shell, "PrimaryToolKey");
            Check(driver.Text.Contains("function sensor(") && project.ScriptDirty, "insert driver");
            Click(session, shell, "UndoKey");
            Check(driver.Text == before, "undo driver");
            Check(workspace.Activate("lab").Succeeded && workspace.Activate("output").Succeeded, "bench");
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
            File.WriteAllText(project.LayoutPath, "{bad");
            docking.Restore();
            session.WaitForIdle();
            Check(project.ScriptStatus.Contains("默认布局") && driver.Text == before, project.ScriptStatus);
            var tree = shell.Find<TreeView<int>>("Explorer");
            Click(session, shell, "ExpandKey");
            Check(!tree.IsExpanded(100), "collapse");
            Click(session, shell, "ExpandKey");
            Check(tree.IsExpanded(100), "expand");
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 100; i++) tree.SelectedKey = i % 4 + 1;
            Check(watch.Elapsed.TotalSeconds < 5 && driver.Text == before, "document switching");
            Console.WriteLine($"100 document switches in {watch.ElapsedMilliseconds} ms");
            Check(project.DocumentName == "lab.json" && !project.CanDebugScript && project.PrimaryTool == "设备接线", "lab selection");
            tree.SelectedKey = 3;
            Check(project.DocumentName == "flow.js" && project.PrimaryTool == "插入测试请求", "flow tools");
            Check(workspace.CloseAsync("flow.js").Result.Succeeded, "clean close");
            tree.SelectedKey = 3;
            Check(!workspace.Snapshot.ClosedItemIds.Contains("flow.js"), "reopen");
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
            Check(project.ScriptPaused && project.InspectionRows.Any(v => v.Name == "amps" && v.Type == "number"),
                project.ScriptOutput);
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
            session.PressKey(Key.S, KeyModifiers.Ctrl);
            session.WaitForIdle();
            Check(!project.ScriptDirty && !project.CanExportScript && File.ReadAllText(sourcePath) == project.ScriptSource, "unpublished save");
            driver.Text = before;
            session.PressKey(Key.W, KeyModifiers.Ctrl);
            Wait(session, () => docking.ClosePrompt == null);
            session.PressKey(Key.Enter);
            Wait(session, () => docking.ClosePrompt != null);
            Check(!project.ScriptDirty && workspace.Snapshot.ClosedItemIds.Contains("driver.js") && File.ReadAllText(sourcePath) == before,
                "saved on close: " + project.ScriptStatus);
            tree.SelectedKey = 3;
            Check(workspace.Unpin("explorer", DockSide.Left).Succeeded, "auto-hide on exit");
            docking.Save(true);
            project.RememberWorkspace();
            project.ShutdownAsync().GetAwaiter().GetResult();
            shell.Dispose();
        }
        using (var session = TestSession.Start("Studio restart", () =>
        {
            project = new(studio, Application.Current!.Dispatcher);
            shell = new(project);
            return shell.Root;
        }, 700, 540, backend: backend, initialize: app => app.Theme = ConsoleBindings.StudioTheme()))
        {
            using var docking = new StudioDock(shell, session.Window);
            project.OpenStudio();
            docking.Restore();
            session.WaitForIdle();
            var snapshot = shell.Find<DockLayout>("Workspace").Workspace.Snapshot;
            Check(shell.Find<ScriptEditor>("Source0").Breakpoint == 5, "restored driver breakpoint");
            Check(project.DocumentName == "flow.js" && snapshot.ClosedItemIds.Contains("driver.js") &&
                snapshot.AutoHidden.Any(item => item.ItemId == "explorer"), "restart " + project.ScriptStatus);
            var toolbar = shell.Find<Toolbar>("MainTools");
            var export = shell.Find<Button>("ExportKey");
            Check(export.WindowBounds.Width == 0, "overflow required");
            toolbar.OpenOverflow();
            session.WaitForIdle();
            Check(toolbar.IsOverflowOpen && export.WindowBounds.Width > 0, "overflow available");
            string? proposed = null;
            project.ChoosePackagePath = name => { proposed = name; return null; };
            var bounds = export.WindowBounds;
            session.ClickAt(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            session.WaitForIdle();
            Check(proposed == "VirtualLab-v1.atepkg", "mouse-triggered export from overflow");
            toolbar.CloseOverflow();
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
            model["A"].Serial = model["B"].Serial = "SN1";
            model["C"].Serial = "SN3";
            model["D"].Serial = "SN4";
            Click(session, view, "StartKey");
            Check(!model.Running && !Directory.Exists(runtime), "duplicate serial");
            model["B"].Serial = "SN2";
            Click(session, view, "StartKey");
            Wait(session, () => model.Running);
            Check(model["A"].State.Contains("合格") && model["D"].State.Contains("超限") && model.CanReport, model.Status + model.Details);
            Check(model.Finished && model["D"].Serial == "SN4", "keep serials with results");
            Capture(session, "runner");
            Click(session, view, "NextKey");
            Check(!model.Finished && model["D"].Serial == "" && model["A"].State == "等待", "next batch");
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
