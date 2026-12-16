using Ate;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    internal static void Upgrade(string root, string folder)
    {
        VisualDesk desk = null!;
        using var ui = TestSession.Start("Upgrade", () =>
        {
            desk = new(root, Application.Current!.Dispatcher);
            return desk.Shell.Root;
        }, 1440, 900, backend: BackendKind.Offscreen, initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        var files = Directory.GetFiles(folder, "*.atevis");
        Check(files.Length == 5, "legacy project count");
        foreach (string source in files)
        {
            var path = Path.Combine(root, Path.GetFileName(source));
            Directory.CreateDirectory(root);
            File.Copy(source, path);
            desk.Choose = () => path;
            ui.PressKey(Key.O, KeyModifiers.Ctrl);
            ui.WaitForIdle();
            var package = RunPackage.Open(Path.ChangeExtension(source, null) + "-v1.atepkg");
            Check(desk.Project.Digest() == package.Digest, "legacy checksum " + package.Name);
            ui.PressKey(Key.S, KeyModifiers.Ctrl);
            ui.WaitForIdle();
            Check(desk.Status.Contains("已保存") && File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(path)),
                "legacy roundtrip " + package.Name + " " + desk.Status);
            var inputs = "ABCD".Select(c => new StationInput(c.ToString(), package.Operation.Prefix + "OLD-" + c)).ToArray();
            var batch = package.RunAsync(root, inputs, default, confirmed: package.Operation.Checks).GetAwaiter().GetResult();
            Check(batch.Results.Count == 4 && batch.Results.All(r => r.State == TestRunState.Completed && r.EvidenceComplete &&
                r.Verdict == (r.StationId == "D" ? TestVerdict.Fail : TestVerdict.Pass)), "legacy package " + package.Name);
            Console.WriteLine($"Upgrade passed: {package.Name}, byte-identical save and 4 station results");
        }
    }
}
