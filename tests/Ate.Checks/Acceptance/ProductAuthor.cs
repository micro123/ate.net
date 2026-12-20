using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

// These fixtures are editable engineering inputs. Never create or patch a published envelope in a test.
internal sealed record VirtualProduct(string Name, string Prefix, string Fault, int Measures, int CompletedBeforeError)
{
    internal static readonly VirtualProduct[] All =
    [
        new("Converter", "PWR-", "DC_SENSE_OPEN", 36, 4),
        new("Temperature", "TMP-", "TEMP_CRC_MISMATCH", 25, 14),
        new("DigitalIO", "DIO-", "DIO_LINK_LOSS", 35, 7),
        new("Amplifier", "AMP-", "AUDIO_CLOCK_LOST", 19, 6)
    ];

    internal string Filename(int version) => $"{Name}-v{version}.atepkg";

    internal ScriptProject Input()
    {
        var files = ScriptProject.Read(Path.Combine("tests", "Ate.Checks", "Fixtures", "Products", Name));
        for (int i = 0; i < files.FileCount; i++) files = files.WithSource(i, files.Source(i).ReplaceLineEndings("\n"));
        return files with { Lab = LabPlan.Parse(files.Lab!).Text().ReplaceLineEndings("\n") };
    }

    internal static ScriptProject Revision(ScriptProject input) => input.WithSource(4,
        input.Source(4).Replace("\"revision\": 1", "\"revision\": 2"));

    internal static void Ensure(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException("Acceptance: " + why);
    }

    internal static void Trial(string root)
    {
        var metrics = new ProductReference();
        foreach (var p in All)
        {
            var project = p.Input();
            foreach (string mode in new[] { "OK", "OUT", "ERR" })
            {
                var test = ScriptBench.RunAsync(root, project, "A", p.Prefix + mode + "-A", projectName:p.Name).GetAwaiter().GetResult();
                var result = test.Result;
                var values = ScriptBench.Measurements(result);
                Console.WriteLine($"{p.Name} {mode}: {result.State} {result.Verdict} {values.Length} recorded, " +
                    $"{values.Count(m => m.Verdict == TestVerdict.Fail)} outside limits");
                bool valid = mode == "ERR"
                    ? result.State == TestRunState.Error && values.Length == p.CompletedBeforeError &&
                      ScriptBench.Describe(result).Any(t => t.Contains(p.Fault))
                    : result.State == TestRunState.Completed && values.Length == p.Measures &&
                      result.Verdict == (mode == "OUT" ? TestVerdict.Fail : TestVerdict.Pass);
                if (!valid) Console.WriteLine(string.Join('\n', ScriptBench.Describe(result)));
                Ensure(valid, p.Name + mode);
                metrics.Verify(p, 1, new RunArchive(root).ReadAsync(test.Key).GetAwaiter().GetResult(), debug:true);
            }
        }
    }

    internal static void Author(string root, string packages, string output, string[] args)
    {
        Directory.CreateDirectory(packages);
        using (var ui = new StudioFixture(root, output, args, lab:false, width:1920, height:1080))
        {
            foreach (var p in All) p.FromBlank(ui, root, packages);
        }
        using var next = new StudioFixture(root, output, args, lab:false);
        foreach (var p in All)
        {
            next.Fill("Project", p.Name);
            next.Click("OpenKey");
            Ensure(next.Model.ProjectInfo == p.Name && next.Model.CanExportScript && !next.Model.ScriptDirty &&
                next.Model.VersionLabel.EndsWith("v3"), $"reopen {p.Name} {next.Model.ScriptStatus}");
            var snapshot = RunPackage.Open(Path.Combine(packages, p.Filename(3))).Release;
            for (int i = 0; i < snapshot.Source.FileCount; ++i)
                Ensure(next.Model.DocumentSource(i) == snapshot.Source.Source(i), $"reopen {snapshot.Source.FileName(i)}");
        }
    }

    private void FromBlank(StudioFixture ui, string root, string destination)
    {
        var input = Input();
        var lab = LabPlan.Parse(input.Lab!);
        var plan = lab.Operator!;
        var vm = ui.Model;
        ui.Fill("Project", Name);
        ui.Click("NewKey");
        string folder = Path.Combine(root, "projects", Name);
        Ensure(vm.ProjectInfo == Name && ScriptProject.Read(folder) == ScriptProject.Empty() && vm.FileCount == 4, "blank " + Name);
        var tree = ui.Shell.Find<TreeView<int>>("Explorer");
        void Edit(int index, string text)
        {
            tree.SelectedKey = index + 1;
            ui.Session.WaitForIdle();
            Ensure(vm.ActiveFile == index, "selected file " + input.FileName(index));
            var editor = index < ScriptProject.Names.Count ? ui.Shell.Find<ScriptEditor>("Source" + index)
                : (ScriptEditor)((ScrollViewer)ui.Workspace.FindItem(input.FileName(index))!.Content!).Content!;
            Ensure(editor.IsEffectivelyVisible && editor.Context!.TryFocus(editor), "focus " + input.FileName(index));
            editor.Select(0, editor.Text.Length);
            Ensure(editor.InsertText(text), "edit " + input.FileName(index));
            ui.Session.WaitForIdle();
            Ensure(vm.DocumentSource(index) == text && vm.ScriptDirty && editor.Text == text, "write " + input.FileName(index));
        }
        Edit(0, input.Driver);
        Edit(1, input.Items);
        Edit(2, input.Flow);
        Edit(3, (lab with { Operator = null }).Text().ReplaceLineEndings("\n"));
        ui.Session.PressKey(Key.N, KeyModifiers.Ctrl | KeyModifiers.Shift);
        ui.Session.WaitForIdle();
        ui.Fill("ModulePath", "fixture.json");
        ui.Click("AddFileKey");
        Edit(4, input.Source(4));
        ui.Click("DependenciesKey");
        Ensure(vm.DependencyInfo.Contains("fixture.json") && vm.DependencyInfo.Contains("→"), vm.ScriptStatus);
        ui.Session.PressKey(Key.O, KeyModifiers.Ctrl | KeyModifiers.Alt);
        ui.Session.WaitForIdle();
        var page = ui.Page("OperatorView");
        ui.Fill("CaptionInput", plan.Caption, page);
        ui.Fill("LaunchInput", plan.StartLabel, page);
        ui.Fill("OrderInput", plan.Order, page);
        ui.Fill("PrefixInput", plan.Prefix, page);
        ui.Fill("ChecksInput", string.Join('\n', plan.Checks), page);
        if (plan.Layout == "tiles") ui.Click("LayoutKey", page);
        ui.Click("UniqueKey", page);
        ui.Click("ReviewKey", page);
        ui.Click("ApplyKey", page);
        Ensure(vm.DocumentSource(3).ReplaceLineEndings("\n") == input.Lab, $"operation {Name} {vm.ConsoleHint}");
        ui.Session.PressKey(Key.S, KeyModifiers.Ctrl);
        ui.Session.WaitForIdle();
        Ensure(!vm.ScriptDirty && vm.CanPublishScript, vm.ScriptStatus);
        Ensure(ui.Workspace.Activate("output").Succeeded, "output");
        ui.Click("CheckKey");
        ui.Wait();
        Ensure(vm.ScriptStatus.Contains("通过"), vm.ScriptStatus + vm.ScriptOutput);
        ui.Click("RunKey");
        ui.Wait();
        Ensure(vm.ScriptStatus.Contains("Completed") && vm.ScriptStatus.Contains("Pass"), vm.ScriptStatus + vm.ScriptOutput);
        tree.SelectedKey = 3;
        ui.Session.WaitForIdle();
        ui.Capture("accept-" + Name);
        ScriptRelease Publish(int version)
        {
            if (vm.ScriptDirty) ui.Click("SaveKey");
            ui.Click("PublishKey");
            ui.Wait();
            Ensure(vm.CanExportScript && vm.VersionLabel.EndsWith("v" + version), vm.ScriptStatus + vm.ScriptOutput);
            string path = Path.Combine(destination, Filename(version));
            vm.ChoosePackagePath = proposed => proposed == Filename(version) ? path : null;
            ui.Click("ExportKey");
            Ensure(File.Exists(path), vm.ScriptStatus);
            var release = RunPackage.Open(path).Release;
            Ensure(release.Name == Name && release.Version == version && release.Source == ScriptProject.Read(folder), "snapshot " + path);
            return release;
        }
        var first = Publish(1);
        Edit(4, Revision(input).Source(4));
        var changed = Publish(2);
        Ensure(first.Digest != changed.Digest && first.Source.Items == changed.Source.Items &&
            first.Source.Source(4) != changed.Source.Source(4), Name + " frozen resource");
        Ensure(ui.Workspace.Activate("versions").Succeeded, "versions");
        ui.Session.WaitForIdle();
        ui.Click("Versions");
        ui.Click("Restore");
        Ensure(vm.ScriptDirty && vm.VersionLabel.EndsWith("v1"), vm.ScriptStatus);
        var rollback = Publish(3);
        Ensure(rollback.Digest == first.Digest && RunPackage.Open(Path.Combine(destination, Filename(1))).Release == first,
            Name + " rollback");
        Console.WriteLine($"{Name} created from blank, debugged, v1 {first.Digest[..12]}, v2 {changed.Digest[..12]}, v3 restored");
    }
}
