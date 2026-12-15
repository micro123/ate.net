using System.Diagnostics;
using System.Text.Json;
using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static class PluginChecks
{
    internal const string Fixture = "tests/Ate.Checks/Fixtures/Plugins";
    private const string Legacy = Fixture + "/scale-v1.json";
    private const string Old = Fixture + "/legacy-run.json";

    private static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException("Plugins: " + why);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (Exception error) when ((error is InvalidDataException or JsonException) && error.Message.Contains(message)) { return; }
        throw new Exception("Expected plug-in refusal: " + message);
    }

    private static PluginPackage Make(string id, string requires = "", string text = "module.exports = 42;",
        string roles = "items", string version = "1.0.0") =>
        PluginCatalog.Seal(new(id, version, "index.js", roles, requires, new([new("index.js", text)])));

    internal static void Run(string root, string output, string[] args)
    {
        Directory.CreateDirectory(root);
        bool published = args.Contains("--published");
        string package = Path.Combine(root, "gain.ateplugin");
        PluginCatalog.Pack(Fixture + "/gain", package);
        var gain = PluginCatalog.Inspect(package).Package;
        var old = File.ReadAllBytes(Legacy);
        var (scale, migrated) = PluginCatalog.Inspect(Legacy);
        Check(migrated && scale.Plugin.Version == "1.0.0" && File.ReadAllBytes(Legacy).SequenceEqual(old), "lossless import");
        Check(gain.Plugin.Files.Count == 2 && gain.Plugin.Requires == "scale@1.0.0", "files + exact version");
        string corrupt = Path.Combine(root, "bad.ateplugin");
        void Invalid(string json, string diagnostic)
        {
            File.WriteAllText(corrupt, json);
            Reject(() => PluginCatalog.Inspect(corrupt), diagnostic);
        }
        Invalid(File.ReadAllText(Legacy).Replace("x * 2", "x * 3"), "摘要");
        Invalid(File.ReadAllText(package).Replace("range.factor", "range.other"), "摘要");
        Invalid(File.ReadAllText(package).Replace("Plugin/2", "Plugin/8"), "格式");
        Invalid(File.ReadAllText(package).Insert(1, "\"Format\":\"ATE.NET/Plugin/2\","), "");
        Invalid("{\"Format\":\"ATE.NET/Plugin/2\"}", "");
        Reject(() => Make("bad", version:"1.*"), "版本");
        Reject(() => Make("id", "bad@1"), "精确");
        Reject(() => Make("id", roles:"network"), "权限");
        Reject(() => Make("id", "other@2.0.0,other@2.0.1"), "精确");
        Reject(() => new PluginLock([new(scale, "items"), new(scale, "items")]), "重复");
        Reject(() => new PluginLock([new(scale, "driver")]), "未声明");
        Reject(() => new PluginLock([new(gain, "items")]), "缺少");
        Reject(() => new PluginLock([new(gain, "driver"), new(scale, "items")]), "未授权");
        Reject(() => new PluginLock([new(Make("scale", "gain@1.1.0"), "items"), new(gain, "items")]), "循环");
        var source = RunPackage.Open(Old).Release.Source;
        var basis = PluginCatalog.Change(source, scale, "items");
        var combined = PluginCatalog.Change(basis, gain, "items");
        Reject(() => PluginCatalog.Change(combined, Make("scale", version:"1.1.0"), "items"), "版本冲突");
        Reject(() => PluginCatalog.Change(combined, Make("scale"), "items"), "摘要不同");
        Reject(() => PluginCatalog.Change(combined, Make("bad", "", "require('plugin:scale');"), "items"), "未声明");
        Reject(() => PluginCatalog.Change(combined, Make("bad", "", "require('../lib/foo.js');"), "items"), "工程范围");
        Reject(() => new ModuleGraph(combined with { Flow = "require('plugin:gain/range.json');" }), "公开入口");
        Reject(() => new ModuleGraph(combined with { Driver = "require('plugin:gain');" }), "未授权");
        var illegal = (combined with { Flow = "require('helper.js')" }).AddFile("helper.js", "require('plugin:gain')");
        Reject(() => new ModuleGraph(illegal), "未授权");
        // Even a newly checksummed envelope must enforce transitive role grants.
        var release = new ScriptRelease("Illegal", 1, illegal, illegal.Digest());
        string invalidPackage = Path.Combine(root, "invalid.atepkg");
        File.WriteAllBytes(invalidPackage, JsonSerializer.SerializeToUtf8Bytes(
            new RunPackage.Envelope(RunPackage.Format, release, RunPackage.Checksum(release))));
        Reject(() => RunPackage.Open(invalidPackage), "未授权");

        string studio = Path.Combine(root, "studio");
        string one = Path.Combine(root, "v1.atepkg"), two = Path.Combine(root, "v2.atepkg"), three = Path.Combine(root, "v3.atepkg");
        var revision = PluginCatalog.Seal(gain.Plugin with { Version = "1.2.0",
            Files = gain.Plugin.Files.Replace(1, "{\"factor\":4}") });
        string update = Path.Combine(root, "update.ateplugin");
        File.WriteAllBytes(update, JsonSerializer.SerializeToUtf8Bytes(revision));
        using (var ui = new StudioFixture(studio, output, args, lab:false, width:1920, height:1080))
        {
            var model = ui.Model;
            var panel = ui.Page("PluginView");
            void Open()
            {
                ui.Session.PressKey(Key.E, KeyModifiers.Ctrl | KeyModifiers.Alt);
                ui.Session.WaitForIdle();
            }
            void Click(string id) => ui.Click(id, panel);
            void Inspect(string path)
            {
                model.ChoosePluginPath = () => path;
                Click("InspectKey");
                Check(!model.CanInstallPlugin && !model.CanRemovePlugin, "explicit consent " + model.PluginDescription);
            }
            void Apply(string path)
            {
                Inspect(path);
                Click("ItemsGrant");
                Click("InstallKey");
            }
            void Export(string dest)
            {
                ui.Click("SaveKey");
                ui.Click("PublishKey");
                ui.Wait();
                Check(model.CanExportScript, model.ScriptStatus + " " + model.ScriptOutput);
                model.ChoosePackagePath = _ => dest;
                ui.Click("ExportKey");
                Check(File.Exists(dest), model.ScriptStatus);
            }
            Open();
            Inspect(corrupt);
            Check(!model.HasPlugins && !model.ScriptDirty, "corrupt candidate");
            Apply(package);
            Check(!model.ScriptDirty && model.ScriptStatus.Contains("缺少"), model.ScriptStatus);
            Inspect(Legacy);
            Check(!model.OffersDriver && !model.OffersFlow && model.OffersItems && model.PluginDescription.Contains("迁移"), "v1 grant");
            Click("ItemsGrant");
            Click("InstallKey");
            Check(model.ScriptDirty && model.PluginsDirty && model.HasPlugins && model.CanSaveScript, model.ScriptStatus);
            Click("RemoveKey");
            Check(!model.HasPlugins && !model.ScriptDirty, "remove");
            ui.Click("UndoKey");
            Open();
            Apply(package);
            Check(model.CurrentPlugins?.Entries.Length == 2 && model.CanRemovePlugin, model.ScriptStatus);
            ui.Capture("studio-plugins");
            Click("PrevKey");
            Click("RemoveKey");
            Check(model.ScriptStatus.Contains("缺少") && model.CurrentPlugins!.Entries.Length == 2, model.ScriptStatus);
            ui.Click("DiffKey");
            Check(model.ScriptOutput.Contains("gain") && model.ScriptOutput.Contains("scale"), "diff");
            model.OpenDocument(0);
            model.ScriptSource = source.Driver;
            model.OpenDocument(1);
            model.ScriptSource = "const convertGain = require('plugin:gain');\nfunction evaluate(_,raw){return convertGain(raw);}";
            model.OpenDocument(2);
            model.ScriptSource = "function* flow(){yield test('amp','read',0,'id','V',12,12);}";
            ui.Session.WaitForIdle();
            Export(one);
            Open();
            Click("NextKey");
            Click("RemoveKey");
            Check(model.ScriptStatus.Contains("缺少") && !model.ScriptDirty, "used by entry " + model.ScriptStatus);
            Apply(update);
            Check(model.ScriptDirty && model.PluginDescription.Contains("1.2.0"), model.ScriptStatus);
            Export(two);
        }
        using (var ui = new StudioFixture(studio, output, args, lab:false))
        {
            var model = ui.Model;
            Check(model.CurrentPlugins?.Get("gain").Package == revision && !model.ScriptDirty, "reopen v2");
            Check(ui.Workspace.Activate("versions").Succeeded, "versions tool");
            ui.Session.WaitForIdle();
            ui.Click("Versions");
            ui.Click("Restore");
            Check(model.ScriptDirty && model.CurrentPlugins?.Get("gain").Package == gain, model.ScriptStatus);
            ui.Click("SaveKey");
            ui.Click("PublishKey");
            ui.Wait();
            model.ChoosePackagePath = _ => three;
            ui.Click("ExportKey");
            Check(RunPackage.Open(three).Release is { Version:3 } restored &&
                RunPackage.Open(one).Release.Digest == restored.Digest, "append-only rollback");
        }
        using (var narrow = new StudioFixture(Path.Combine(root, "small"), output, args, width:960, height:600))
        {
            narrow.Model.ChoosePluginPath = () => Legacy;
            narrow.Session.PressKey(Key.E, KeyModifiers.Ctrl | KeyModifiers.Alt);
            narrow.Session.WaitForIdle();
            var panel = narrow.Page("PluginView");
            var viewport = narrow.Shell.Find<ScrollViewer>("PluginViewport");
            Check(viewport.ScrollableWidth > 0 && viewport.ScrollableHeight > 0, "narrow layout");
            void Reach(string key)
            {
                viewport.BringIntoView(panel.Find<Button>(key));
                narrow.Session.WaitForIdle();
                narrow.Click(key, panel);
            }
            Reach("InspectKey");
            var code = panel.Find<TextBox>("Contents");
            Check(code.IsReadOnly && code.Context!.TryFocus(code) && code.Text.Contains("x * 2"), "inspect focus");
            Reach("ItemsGrant");
            Reach("InstallKey");
            Check(narrow.Model.CurrentPlugins?.Get("scale").Grant == "items" && narrow.Model.ScriptDirty, "narrow grant");
        }
        File.Delete(package);
        File.Delete(update);
        Directory.Delete(studio, true);
        if (published)
        {
            using var runner = new RunnerClient(Path.Combine(root, "rejected"));
            Check(!runner.Load(invalidPackage, false).Loaded, "published invalid grants");
        }
        foreach (var (path, value) in new[] { (Old, 2), (one, 12), (two, 16), (three, 12) })
        {
            var watch = Stopwatch.StartNew();
            string name = Path.GetFileNameWithoutExtension(path);
            var archive = FrozenChecks.Batch(Path.GetFullPath(path), Path.Combine(root, name), "SN-", published, value == 16 ? 1 : 0);
            var rows = archive.SearchAsync("").Result.Rows;
            Check(rows.Length == 4, name);
            foreach (var row in rows)
            {
                var rec = archive.ReadAsync(row.Key).Result;
                Check(rec is { IntegrityVerified:true, ReportVerified:true } && row.Simulation &&
                    row.Verdict == (value == 16 ? TestVerdict.Fail : TestVerdict.Pass) &&
                    ScriptBench.Measurements(rec.Run).Single().Value == value, row.Serial);
            }
            Check(watch.Elapsed.TotalSeconds < 30, name);
            Console.WriteLine($"{name} four stations at {value} V: {watch.ElapsedMilliseconds} ms");
        }
        Console.WriteLine("Plugin validation, grants, migration, Studio rollback and isolated execution passed");
    }
}
