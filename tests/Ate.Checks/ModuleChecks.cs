using System.Diagnostics;
using Ate;
using Ate.Scripts;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static class ModuleChecks
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Modules: " + message);
    }
    private static void Refuse(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException e) when (e.Message.Contains(message)) { return; }
        throw new InvalidOperationException("Missing diagnostic: " + message);
    }

    internal static ScriptProject Example() => new ScriptProject(
        "const meter = require('./lib/io/meter.js');\nfunction exchange(){return meter();}",
        "const scale = require('lib/scale.js');\nfunction evaluate(item, raw){return scale(raw);}",
        "function* flow(){ yield test('gain','read',0,'id','V',8,8); }")
        .AddFile("lib/io/meter.js", "const scale = require('../scale.js');\nmodule.exports = () => scale(2);")
        .AddFile("lib/scale.js", "const cfg = require('../assets/量程.json');\nmodule.exports = v => v * cfg.gain;")
        .AddFile("assets/量程.json", "{\"gain\":2}")
        .AddFile("notes/readme.txt", "仅仿真");

    public static void Run(string root, bool published)
    {
        string folder = Path.Combine(root, "source");
        var example = Example();
        example.Create(folder);
        Check(ScriptProject.Read(folder) == example, "structural equality");
        var relocated = Path.Combine(root, "moved-project");
        Directory.Move(folder, relocated);
        var moved = ScriptProject.Read(relocated);
        var graph = new ModuleGraph(moved);
        Check(graph.Dependencies("lib/io/meter.js").Single().Resolved == "lib/scale.js", "relative link");
        Check(moved.Digest() == example.Digest(), "portable digest");
        Refuse(() => new ModuleGraph(moved with { Driver = "require('bad.js')" }), "driver.js:1");
        Refuse(() => new ModuleGraph(moved.WithSource(5, "require('./io/meter.js')")), "循环依赖");
        Refuse(() => new ModuleGraph(moved with { Flow = "require(name)" }), "固定文件名");
        Refuse(() => new ModuleGraph(moved with { Items = "require('../escape.js')" }), "工程范围");
        Refuse(() => new ModuleGraph(moved.WithSource(6, "{bad")), "量程.json:1");
        foreach (var path in new[] { "../outside.js", "d:/lib/a.js", "Lib/Scale.js", "aux.js", "driver.js", "bad.js/.x.js" })
            Refuse(() => moved.AddFile(path, ""), "");
        Refuse(() => moved.AddFile("big.txt", new string('字', 22000)).CheckSize(), "64 KiB");
        var added = moved.AddFile("test/part.csv", "a,b\n1,2");
        added.Save(relocated, moved);
        Check(ScriptProject.Read(relocated) == added, "save new folder");
        var external = Path.Combine(relocated, "existing.txt");
        File.WriteAllText(external, "untouched");
        try
        {
            (added with { Flow = "x" }).AddFile("existing.txt", "replacement").Save(relocated, added);
            throw new Exception("overwrote existing file");
        }
        catch (IOException) { }
        Check(File.ReadAllText(external) == "untouched" && ScriptProject.Read(relocated) == added, "save rollback");

        var old = Publisher.Publish(root, "Modules", 0, added, default);
        string package = Path.Combine(root, "modules.atepkg");
        Publisher.Export(root, old.Name, 1, package);
        string digest = old.Digest;
        var changed = added.WithSource(6, "{\"gain\":3}");
        changed.Save(relocated, added);
        var next = Publisher.Publish(root, "Modules", 1, changed, default);
        Check(next.Digest != digest && ScriptRelease.At(root, "Modules", 1).Source == added, "versioned resource");
        Directory.Delete(relocated, true);
        Directory.Delete(Path.Combine(root, "published"), true);
        var image = RunPackage.Open(package);
        Check(image.Release.Source == added && image.Release.Digest == digest, "frozen extras");
        var watch = Stopwatch.StartNew();
        var output = Path.Combine(root, "runtime");
        if (published)
        {
            using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath("build/managed/publish/Ate.Runner/release/Ate.Runner.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--run", package, output, "MOD1", "MOD2", "MOD3", "MOD4" }
            })!;
            Check(process.WaitForExit(30000) && process.ExitCode == 0, "published CLI");
        }
        else
        {
            var batch = image.RunAsync(output, [new("A","MOD1"),new("B","MOD2"),new("C","MOD3"),new("D","MOD4")], default).GetAwaiter().GetResult();
            Check(batch.Results.All(r => r.Verdict == TestVerdict.Pass), "2 * 2 * 2");
        }
        var archive = new RunArchive(output);
        var rows = archive.SearchAsync("MOD").Result.Rows;
        Check(rows.Length == 4 && rows.All(row => row.Verdict == TestVerdict.Pass && archive.ReadAsync(row.Key).Result.ReportVerified), "four records");
        Check(watch.Elapsed.TotalSeconds < 30, "run time");
        Console.WriteLine($"Frozen module package moved, 4/4 pass at 8 V in {watch.ElapsedMilliseconds} ms");
    }

    public static void Studio(TestSession session, StudioShell shell, Action<string> click, Action<string> capture)
    {
        var model = shell.ViewModel;
        var dock = shell.Find<DockLayout>("Workspace").Workspace;
        var tree = shell.Find<TreeView<int>>("Explorer");
        Check(dock.Activate("modules").Succeeded, "module tool");
        session.WaitForIdle();
        model.NewFilePath = "lib/测量/gain.js";
        click("AddFileKey");
        Check(model.ActiveFile == 4 && model.ScriptDirty && model.FileCount == 5, "add tab " + model.ScriptStatus);
        var tab = dock.FindItem("lib/测量/gain.js")!;
        var editor = (ScriptEditor)((ScrollViewer)tab.Content!).Content!;
        Check(editor.IsEffectivelyVisible && editor.Text.Contains("module.exports"), "module editor");
        editor.Text = "module.exports = x => x * 2;";
        tree.SelectedKey = 1;
        tree.SelectedKey = 5;
        session.WaitForIdle();
        Check(model.ScriptSource == editor.Text && editor.Text.Contains("x * 2"), "module switch");
        click("DependenciesKey");
        Check(model.DependencyInfo.Contains("lib/测量/gain.js"), model.ScriptStatus);
        capture("modules");
        click("UndoKey");
        click("UndoKey");
        Check(dock.FindItem("lib/测量/gain.js") == null && model.FileCount == 4 && !model.ScriptDirty, "undo new file");
        var shared = Path.Combine(Path.GetDirectoryName(model.LayoutPath)!, "shared.js");
        File.WriteAllText(shared, "module.exports = 2;");
        model.ChooseImportPath = () => shared;
        model.NewFilePath = "libs/";
        click("ImportFileKey");
        File.WriteAllText(shared, "module.exports = 3;");
        Check(model.DocumentName == "libs/shared.js" && model.ScriptSource == "module.exports = 2;", "import by value");
        click("UndoKey");
        Check(!model.ScriptDirty && model.FileCount == 4, "undo imported file");
        Check(dock.Activate("lab").Succeeded, "lab");
        tree.SelectedKey = 1;
        session.WaitForIdle();
    }
}
