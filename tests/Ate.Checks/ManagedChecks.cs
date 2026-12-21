using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Editing;
using SimpleSharp.TestEngine;

internal static partial class ManagedChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("C# 仿真  " + message);
    }

    private static int Line(string source, string text)
    {
        int offset = source.IndexOf(text, StringComparison.Ordinal);
        Check(offset >= 0, "missing statement " + text);
        return source.AsSpan(0, offset).Count('\n') + 1;
    }

    internal static void Run(string root, string output, string[] args)
    {
        var source = Templates.Managed();
        if (args.Contains("--editor-performance")) { EditorPerformance(source); return; }
        if (args.Contains("--startup-performance")) { StartupPerformance(source).GetAwaiter().GetResult(); return; }
        var image = ManagedCompiler.Build(source, default);
        Check(image == ManagedCompiler.Build(source, default), "non-deterministic build");
        Check(image.SdkSource.Contains("IVoltageSource Supply") && image.SdkSource.Contains("CheckOutputAsync") &&
            !image.SdkSource.Contains("class Probe"), "generated contract");
        if (!args.Contains("--editor-only"))
        {
            CheckCompilerParity(source, image, false);
            CheckCompilation(root, source, image);
            CheckExecution(root, source, image).GetAwaiter().GetResult();
        }
        var pauses = new List<ScriptPause>();
        var debug = new DebugPoint(new([new("LoadSweep.cs", Line(source.Flow, "var voltage"), "point.Value == 0.5")],
            ["point.Value * 2", "missing"]), (pause, token) =>
        {
            Console.WriteLine($"{pause.File}:{pause.Line} {pause.Reason} / {pause.Depth} {pause.Variables}");
            pauses.Add(pause);
            return Task.FromResult(pauses.Count switch { 1 => DebugAction.Into, 2 => DebugAction.Out,
                3 => DebugAction.Over, 4 => DebugAction.Into, _ => DebugAction.Resume });
        });
        var debugImage = ManagedCompiler.Build(source, default, debug.Plan);
        if (!args.Contains("--editor-only")) CheckCompilerParity(source, debugImage, true);
        var run = ScriptBench.RunManagedAsync(root, source, debugImage, "A", "CS-DEBUG", default, "Sweep", debug)
            .GetAwaiter().GetResult();
        Check(run.Result.Verdict == TestVerdict.Pass && run.Result.Steps.Count == 9,
            string.Join("\n", ScriptBench.Describe(run.Result)));
        Check(pauses.Select(p => p.File).SequenceEqual(["LoadSweep.cs", "Meter.cs", "LoadSweep.cs", "LoadSweep.cs", "TestItems.cs"]) &&
            pauses[0].Watches[0] == "1" && pauses[0].Watches[1].StartsWith('⚠') &&
            pauses[1].Frames.Length == 2 && pauses[4].Depth == 2, "source stepping or watches");
        Console.WriteLine("C# typed SDK, deterministic images, conditional breakpoint and step into/over/out verified.");
        var work = Path.Combine(root, "studio");
        Editor(work, output, args, source, image);
        Reopen(work, output, args);
        if (!args.Contains("--editor-only")) CheckRunner(root, work, output, args);
    }

    private static void Editor(string work, string output, string[] args, ScriptProject source, ManagedImage image)
    {
        var limited = new ScriptEditor { Document = CodeDocument.FromText("a") };
        var exactly = CodeDocument.FromText(new string('字', 21845));
        Check(limited.ReplaceRange(1, 0, exactly) && !limited.ReplaceRange(0, 0, CodeDocument.FromText("x")) &&
            !limited.ReplaceRange(0, 0, CodeDocument.FromText(new string('x', 100000))),
            "document splices preserve the 64 KiB UTF-8 budget");
        limited.Undo();
        Check(limited.Text == "a", "rejected changes do not enter undo history");
        using var ui = new StudioFixture(work, output, args, false, 1920, 1080);
        var model = ui.Model;
        ui.Fill("Project", "MySweep");
        ui.Click("NewManagedKey");
        Check(model.ManagedProject && model.DocumentName == "LoadSweep.cs" && model.ScriptSource == source.Flow,
            model.ScriptStatus);
        ui.Session.PressKey(Key.F6);
        ui.Wait(() => model.Busy);
        Check(model.ScriptStatus.Contains("编译通过"), model.ScriptStatus + model.ScriptOutput);
        ui.Capture("managed-editor");
        var results = ui.Page("ResultPanel");
        Check(model.ShowManagedOutput && model.OutputHeading == "编译成功" && model.ManagedOutputRows.Length == 3 &&
            !model.OutputIsRun && !model.ShowOutputLog && model.OutputTime.StartsWith("耗时"), "build output");
        ui.Click("ToggleLog", results);
        var transcript = results.Find<TextBox>("Transcript");
        Check(model.ShowOutputLog && transcript.IsReadOnly && transcript.Text.Contains(image.Driver.DllHash), "detailed log");
        ui.Capture("managed-log");
        ui.Session.PressKey(Key.Escape);
        ui.Session.WaitForIdle();
        Check(!model.ShowOutputLog, "return to summary");
        ui.Click("OpenResult", results);
        var generated = ui.Shell.Find<ScriptEditor>("GeneratedSdk");
        Check(generated.IsReadOnly && generated.IsEffectivelyVisible && generated.Text == image.SdkSource, "generated SDK view");
        ui.Capture("managed-sdk");
        Check(ui.Workspace.Snapshot.ClosedItemIds.Contains("@plugins") && ui.Workspace.Snapshot.ClosedItemIds.Contains("@network"),
            "JS-only tabs in C# project");
        model.OpenDocument(2);
        ui.Session.WaitForIdle();
        var editor = ui.Shell.Find<ScriptEditor>("Source2");
        int position = source.Flow.IndexOf("MeasureVoltageAsync", StringComparison.Ordinal);
        editor.GoTo(position + 4, 0);
        ui.Session.PressKey(Key.Space, KeyModifiers.Ctrl | KeyModifiers.Shift);
        ui.Session.WaitForIdle();
        Check(model.ScriptHelp.Contains("MeasureVoltageAsync") && model.ScriptHelp.Contains("Task<Volts>") &&
            model.ScriptHelp.Contains("CancellationToken"), "signature " + model.ScriptHelp + " / " + model.ScriptStatus);
        ui.Session.PressKey(Key.F12);
        ui.Session.WaitForIdle();
        Check(generated.IsEffectivelyVisible && generated.Text.Substring(generated.SelectionStart, generated.SelectionLength)
            == "MeasureVoltageAsync", "SDK definition " + model.ScriptStatus);
        model.OpenDocument(2);
        ui.Session.WaitForIdle();
        editor.GoTo(source.Flow.IndexOf("OutputAsync", StringComparison.Ordinal) + 3, 0);
        ui.Session.PressKey(Key.F12);
        ui.Session.WaitForIdle();
        var items = ui.Shell.Find<ScriptEditor>("Source1");
        Check(model.DocumentName == "TestItems.cs" && items.Text.Substring(items.SelectionStart, items.SelectionLength)
            == "OutputAsync", "test item definition " + model.ScriptStatus);
        model.OpenDocument(2);
        ui.Session.WaitForIdle();
        editor.GoTo(position, "MeasureVoltageAsync".Length);
        Check(editor.InsertText("MeasureVol"), "partial method input");
        ui.Session.PressKey(Key.Space, KeyModifiers.Ctrl);
        ui.Session.WaitForIdle();
        Check(editor.Text == source.Flow && model.ScriptSource == source.Flow && !model.ScriptDirty && !model.ShowManagedOutput,
            "semantic Ctrl+Space completion " + model.ScriptStatus);
        model.OpenDocument(0);
        ui.Session.WaitForIdle();
        ui.Fill("Source0", source.Driver.Replace("new Volts", "new Amperes"));
        model.OpenDocument(2);
        ui.Session.WaitForIdle();
        ui.Fill("Source2", source.Flow.Replace("bench.Nominal", "new Amperes(5)"));
        ui.Wait(() => model.CompileSummary.Contains("正在"));
        Check(model.ManagedDiagnostics.Length == 2 && model.ManagedDiagnostics[0].Code == "CS0029" &&
            model.ManagedDiagnostics[1].Code == "CS1503", "debounced errors " + model.CompileSummary);
        var marked = editor.DiagnosticAt(editor.Text.IndexOf("new Amperes", StringComparison.Ordinal));
        Check(marked is { Length: > 0 } && marked.Value.Message.Contains("CS1503"), "inline compiler span");
        ui.Session.PressKey(Key.F6);
        ui.Wait();
        Check(model.ScriptStatus.Contains("编译失败") && !model.ShowManagedOutput && !model.CanExportScript,
            "displayed stale success for broken C# draft");
        var errors = ui.Shell.Find<DataGrid<int>>("ErrorList");
        Check(errors.IsEffectivelyVisible && model.DiagnosticId == 1, "error list not selected");
        ui.Capture("managed-errors");
        ui.Click("LocateDiagnosticKey");
        var driver = ui.Shell.Find<ScriptEditor>("Source0");
        Check(model.DocumentName == "Meter.cs" && driver.ActiveLine == Line(source.Driver, "new Volts") &&
            driver.CaretIndex == driver.Text.IndexOf("new Amperes", StringComparison.Ordinal), "click diagnostic line or column");
        errors.Context!.TryFocus(errors);
        ui.Session.PressKey(Key.Down);
        ui.Session.PressKey(Key.Enter);
        ui.Session.WaitForIdle();
        Check(model.DocumentName == "LoadSweep.cs" && model.DiagnosticId == 2 &&
            editor.CaretIndex == editor.Text.IndexOf("new Amperes", StringComparison.Ordinal), "keyboard diagnostic navigation");
        ui.Fill("Source2", source.Flow);
        model.OpenDocument(0);
        ui.Session.WaitForIdle();
        ui.Fill("Source0", source.Driver);
        model.OpenDocument(2);
        ui.Wait(() => model.CompileSummary.Contains("正在"));
        Check(model.ManagedDiagnostics.Length == 0 && !model.ScriptDirty && editor.Diagnostics.Count == 0 &&
            driver.Diagnostics.Count == 0, "clearing stale diagnostics");
        editor.SelectLine(1);
        ui.Session.PressKey(Key.F9);
        model.OpenDocument(0);
        ui.Session.WaitForIdle();
        ui.Session.PressKey(Key.F5);
        ui.Wait();
        Check(model.ManagedDiagnostics is [{ File: "LoadSweep.cs", Line: 1, Code: "ATE1008" }] &&
            !model.ShowManagedOutput && !model.ScriptPaused, "invalid breakpoint location " + model.ScriptOutput);
        ui.Click("LocateDiagnosticKey");
        Check(model.DocumentName == "LoadSweep.cs" && editor.ActiveLine == 1, "locate invalid breakpoint");
        ui.Session.PressKey(Key.F9);
        editor.SelectLine(Line(source.Flow, "var current"));
        ui.Session.PressKey(Key.F9);
        ui.Session.PressKey(Key.F5);
        ui.Wait(() => model.Busy && !model.ScriptPaused);
        Check(model.ScriptPaused && model.InspectionRows.Any(r => r.Name == "voltage" && r.Type == "Volts"),
            model.ScriptStatus + model.ScriptOutput);
        Check(editor.ExecutionLine == model.LastPause!.Line && driver.ExecutionLine == 0, "paused line");
        ui.Capture("managed-pause");
        ui.Session.PressKey(Key.F11);
        ui.Wait(() => model.Busy && !model.ScriptPaused);
        Check(model.ScriptPaused && model.DocumentName == "Meter.cs" && editor.ExecutionLine == 0 &&
            driver.ExecutionLine == model.LastPause!.Line, "cross-file execution line " + model.ScriptStatus + model.ScriptOutput);
        ui.Click("StopKey");
        ui.Wait(() => model.Busy);
        Check(!model.ScriptPaused && model.LastPause == null && model.StackRows.Length == 0 &&
            driver.ExecutionLine == 0, "stop while paused");
        CheckStudioPublish(ui, work, source);
        Console.WriteLine("Studio C# project, build, editor breakpoint, variables, cross-file navigation and stop verified.");
    }

    private static void CheckStudioPublish(StudioFixture ui, string work, ScriptProject source)
    {
        var model = ui.Model;
        ui.Session.PressKey(Key.F5, KeyModifiers.Ctrl);
        ui.Wait();
        Check(model.OutputIsRun && model.ShowManagedOutput && model.OutputPass && model.ManagedOutputRows.Length == 9,
            "simulation output " + model.ScriptStatus);
        ui.Capture("managed-run");
        ui.Click("PublishKey");
        ui.Wait();
        Check(model.CanExportScript && model.OutputHeading.Contains("发布成功") && model.ShowManagedOutput, model.ScriptStatus);
        model.ChoosePackagePath = filename => Path.Combine(work, filename);
        ui.Click("ExportKey");
        var first = Path.Combine(work, "MySweep-v1.atepkg");
        Check(RunPackage.Open(first).Release.Source == source && !model.ShowManagedOutput, model.ScriptStatus);
        var folder = Path.Combine(work, "projects", "MySweep");
        var meter = Path.Combine(folder, "Meter.cs");
        File.AppendAllText(meter, "// external");
        model.ChoosePackagePath = _ => Path.Combine(work, "stale.atepkg");
        ui.Click("ExportKey");
        Check(!File.Exists(Path.Combine(work, "stale.atepkg")) && model.ScriptStatus.Contains("重新打开"), "stale export");
        File.WriteAllText(meter, source.Driver);

        ui.Session.PressKey(Key.I, KeyModifiers.Ctrl | KeyModifiers.Alt);
        ui.Session.WaitForIdle();
        var devices = ui.Page("InstrumentsView");
        Check(!devices.Find<Button>("ConnectKey").IsEffectivelyVisible, "C# manual controls");
        model.InstrumentId = 3;
        ui.Click("SetupKey", devices);
        ui.Fill("RoleInput", "line-dmm", devices);
        ui.Click("UpdateKey", devices);
        Check(model.ManagedSdkSource.Contains("IMultimeter Line_dmm") && model.ScriptDirty &&
            !model.CanExportScript && model.DocumentSource(3).Contains("line-dmm"), model.ScriptStatus);
        ui.Click("SdkKey", devices);
        Check(ui.Shell.Find<ScriptEditor>("GeneratedSdk").Text == model.ManagedSdkSource, "updated SDK view");
        ui.Session.PressKey(Key.N, KeyModifiers.Ctrl | KeyModifiers.Shift);
        ui.Session.WaitForIdle();
        ui.Fill("ModulePath", "lib/Calibration.cs");
        ui.Click("AddFileKey");
        Check(model.DocumentName == "lib/Calibration.cs", model.ScriptStatus);
        model.ScriptSource = "public static class Calibration { public const double Offset = 0; }";
        ui.Session.WaitForIdle();
        ui.Click("SaveKey");
        Check(!model.ScriptDirty && !model.CanExportScript && ScriptProject.Read(folder).Find("lib/Calibration.cs") == 4, "save extra source");
        ui.Click("PublishKey");
        ui.Wait();
        Check(model.CanExportScript && model.VersionLabel == "选择 v2", model.ScriptStatus + model.ScriptOutput);
        Check(RunPackage.Open(first).Release.Source == source, "frozen package changed");
        Check(ui.Workspace.Activate("versions").Succeeded, "open version pane");
        ui.Session.WaitForIdle();
        ui.Click("Versions");
        ui.Click("Restore");
        Check(model.DocumentName == "LoadSweep.cs" && model.ScriptDirty && !model.CanExportScript &&
            model.FileCount == 4 && model.ManagedSdkSource.Contains("IMultimeter Meter"), model.ScriptStatus);
        ui.Click("UndoKey");
        Check(!model.ScriptDirty && model.CanExportScript && model.FileCount == 5, "undo version restore");
        ui.Fill("Project", "LoadSweep");
        ui.Click("OpenKey");
        Check(!model.ManagedProject && model.DocumentName == "flow.js" && ui.Workspace.Snapshot.ClosedItemIds.Contains("@sdk") &&
            ui.Workspace.Snapshot.ClosedItemIds.Contains("errors") && !ui.Workspace.Snapshot.ClosedItemIds.Contains("@network"),
            "JS switch " + model.ScriptStatus);
        ui.Fill("Project", "MySweep");
        ui.Click("OpenKey");
        Check(model.ManagedProject && model.FileCount == 5 && model.CanExportScript, "reopen C#");
        model.OpenDocument(4);
        ui.Session.WaitForIdle();
        model.RememberWorkspace();
        ui.Dock.Save(false);
    }

    private static void Reopen(string work, string output, string[] args)
    {
        using var ui = new StudioFixture(work, output, args, false, 1280, 720);
        ui.Dock.Restore();
        ui.Session.WaitForIdle();
        var model = ui.Model;
        Check(model.ManagedProject && model.DocumentName == "lib/Calibration.cs" && model.CanExportScript,
            "workspace restore " + model.ScriptStatus + " " + model.DocumentName);
        ui.Session.PressKey(Key.F6);
        ui.Wait();
        Check(model.ShowManagedOutput && model.OutputHeading.Contains("编译成功"), "reopened build " + model.ScriptOutput);
        ui.Capture("managed-compact");
        // An entry may move into a registered source module. Navigation must follow
        // the compiled type instead of assuming it lives in the default template file.
        model.ScriptSource = model.DocumentSource(2).Replace("public sealed class LoadSweep",
            "namespace Demo;\npublic sealed class SweepFromLibrary");
        model.OpenDocument(2);
        model.ScriptSource = "// Entry moved to lib/Calibration.cs\n";
        ui.Session.PressKey(Key.F6);
        ui.Wait();
        Check(model.ShowManagedOutput && model.ManagedOutputRows[2].Entry == "Demo.SweepFromLibrary", model.ScriptOutput);
        var results = ui.Page("ResultPanel").Find<DataGrid<int>>("Results");
        results.Context!.TryFocus(results);
        ui.Session.PressKey(Key.Down);
        ui.Session.PressKey(Key.Down);
        ui.Session.PressKey(Key.Enter);
        ui.Session.WaitForIdle();
        Check(model.DocumentName == "lib/Calibration.cs", "output entry source " + model.DocumentName);
        Console.WriteLine("C# editor, diagnostics, generated SDK, save, publish, restore and 1280x720 reopen verified.");
    }
}
