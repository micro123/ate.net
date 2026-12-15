using System.Diagnostics;
using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static class SpecificationChecks
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Specifications: " + message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException e) when (e.Message.Contains(message)) { return; }
        throw new Exception("Accepted invalid specification " + message);
    }

    public static void Run(string root, string output, string[] args)
    {
        var demo = Templates.Demo();
        var voltage = demo.Library[1] with { ResultRange = new(0, 20, "V") };
        var lab = SpecificationBook.UpdateItem(demo, voltage, 1);
        Reject(() => SpecificationBook.UpdateItem(lab, voltage), "重复");
        Reject(() => SpecificationBook.UpdateItem(lab, voltage with { Unit = "mV" }, 1), "单位冲突");
        Reject(() => SpecificationBook.UpdateItem(lab, voltage with { Max = -1 }, 1), "参数范围");
        Reject(() => SpecificationBook.UpdateItem(lab, voltage with { ResultRange = new(0, 10) }, 1), "DC12");
        Reject(() => SpecificationBook.UpdateItem(lab, voltage, 1, true), "引用");
        Reject(() => SpecificationBook.Batch(lab, "* 输出电压 0 5 V\nDC12 输出电压 1 6 V"), "重复");
        Reject(() => SpecificationBook.Batch(lab, "DC12 输出电压 0 NaN V"), "有限");
        Reject(() => SpecificationBook.Batch(lab, "DC12 输出电压 0 21 V"), "结果范围");
        Reject(() => SpecificationBook.Batch(lab, "DC5 输出电压 10 0 V"), "倒置");
        Reject(() => SpecificationBook.Batch(lab, "unknown 输出电压 0 5 V"), "产品");
        Reject(() => SpecificationBook.Batch(lab, "DC12 missing 0 5 V"), "测试项");
        Reject(() => (lab with { Routes = lab.Routes.Select(r => r.Role == "meter" ? r with { Unit = "A" } : r).ToArray() }).Validate(), "单位");
        var bound = lab with { Sequence = [lab.Sequence[1] with { Bindings = new(High:"nominal + 15.1") }] };
        Reject(bound.Validate, "结果范围");
        Reject(() => bound.ApplyProduct("DC5"), "表达式");
        var duplicateKey = lab.Text().Replace("\"Low\": 4.95", "\"Low\": 3, \"Low\": 4.95", StringComparison.Ordinal);
        Require(duplicateKey != lab.Text(), "fixture");
        Reject(() => LabPlan.Parse(duplicateKey), "lab.json");
        var old = demo with { Library = demo.Library.Select(i => i with { Category = null }).ToArray() };
        Require(LabPlan.Parse(old.Text()).Text() == old.Text() && !old.Text().Contains("Category"), "legacy JSON");
        var many = Enumerable.Range(1, 64).Select(n => voltage with { Name = "V" + n }).ToArray();
        var dense = demo with { Library = many, Sequence = [], Products = Enumerable.Range(1, 32)
            .Select(n => new ProductSpec("P" + n, 5, 0, many.ToDictionary(i => i.Name, i => new Limits(1, 2, "V")))).ToArray() };
        var elapsed = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) dense.Validate();
        Require(elapsed.Elapsed.TotalSeconds < 5, "validation budget");
        Console.WriteLine($"32 x 64 product limits checked 100 times in {elapsed.ElapsedMilliseconds} ms");
        Reject(() => Templates.Laboratory(dense).CheckSize(), "64 KiB");

        var home = Path.Combine(root, "studio");
        var first = Path.Combine(root, "v1.atepkg");
        var second = Path.Combine(root, "v2.atepkg");
        using (var ui = new StudioFixture(home, output, args, width: 1920, height: 1080))
        {
            var model = ui.Model;
            void Show()
            {
                ui.Session.PressKey(Key.P, KeyModifiers.Ctrl | KeyModifiers.Alt);
                ui.Session.WaitForIdle();
            }
            Show();
            var panel = ui.Page("SpecificationsView");
            void Click(string key) => ui.Click(key, panel);
            void Fill(string key, string text) => ui.Fill(key, text, panel);
            var catalog = panel.Find<DataGrid<int>>("Catalog");
            void Select(DataGrid<int> grid, int index, int expected)
            {
                grid.ScrollIntoView(index);
                ui.Session.WaitForIdle();
                var area = grid.WindowBounds;
                ui.Session.ClickAt(area.X + 55, area.Y + grid.HeaderHeight + (index + 0.5) * grid.ItemHeight - grid.VerticalOffset);
                ui.Session.WaitForIdle();
                Require(grid.SelectedKey == expected, $"{grid.SelectedKey} != {expected}");
            }
            Select(catalog, Array.FindIndex(model.SpecItems, i => i.Id == 2), 2);
            Require(model.SpecItemId == 2, "selected catalog " + model.SpecItemId);
            Fill("CategoryInput", "稳态");
            Fill("ResultMin", "0");
            Fill("ResultMax", "20");
            Click("ChangeKey");
            Require(model.SpecItems.Single(x => x.Id == 2).Category == "稳态", model.ScriptStatus);
            Click("RemoveKey");
            Require(model.ScriptStatus.Contains("引用"), model.ScriptStatus);
            Click("ShareKey");
            Require(model.SpecItems.Any(i => i.Origin == "共享"), model.ScriptStatus);
            ui.Capture("specifications-library");
            ui.Click("SaveKey");
            ui.Fill("Project", "Matrix");
            ui.Click("LabNewKey");
            Show();
            Select(catalog, Array.FindIndex(model.SpecItems, i => i.Id == 65), 65);
            Click("ImportKey");
            Require(LabPlan.Parse(model.DocumentSource(3)).Library[1].ResultRange == voltage.ResultRange, model.ScriptStatus);
            panel.Find<TabControl>("Tabs").SelectedIndex = 1;
            ui.Session.WaitForIdle();
            Click("EditProductKey");
            Fill("ProductInput", "Scan");
            Fill("NominalInput", "8");
            Fill("ResistanceInput", "0.05");
            Click("StoreKey");
            Require(model.MatrixTitle.Contains("Scan"), model.ScriptStatus);
            var before = model.DocumentSource(3);
            Fill("DraftInput", "Scan 输出电压 7.90 8.05 V\n* 纹波 0 0.25 mV");
            Click("BatchKey");
            Require(model.DocumentSource(3) == before && model.ScriptStatus.Contains("第 2 行") &&
                model.ScriptStatus.Contains("单位冲突"), model.ScriptStatus);
            Fill("DraftInput", "Scan 输出电压 7.90 8.05 V\n* 纹波 0 0.25 V");
            Click("BatchKey");
            var matrix = LabPlan.Parse(model.DocumentSource(3));
            Require(matrix.Products!.All(p => p.Limits["纹波"].High == 0.25) && matrix.Nominal == 5, model.ScriptStatus);
            Select(panel.Find<DataGrid<int>>("Matrix"), 1, 2);
            Click("CopyKey");
            Require(model.MatrixDraft.StartsWith("Scan 输出电压 7.9"), model.MatrixDraft);
            ui.Capture("specifications-matrix");
            Click("ClearKey");
            Require(!LabPlan.Parse(model.DocumentSource(3)).Products![2].Limits.ContainsKey("输出电压"), model.ScriptStatus);
            ui.Click("UndoKey");
            Show();
            Click("ActivateKey");
            var draft = model.DocumentSource(3);
            Require(LabPlan.Parse(draft).Sequence[1].Low == 7.9, model.ScriptStatus);
            ui.Click("SaveKey");
            ui.Click("OpenKey");
            Require(model.DocumentSource(3) == draft && !model.ScriptDirty, "reopen");
            model.ChoosePackagePath = _ => first;
            ui.Click("PublishKey");
            ui.Wait();
            ui.Click("ExportKey");
            Require(File.Exists(first), model.ScriptStatus);
        }
        var lib = new SharedItems(home);
        lib.Save(voltage with { Method = "changed", Category = "另一个项目" });
        var v1 = RunPackage.Open(first).Release;
        var source = v1.Source;
        var newer = SpecificationBook.Batch(LabPlan.Parse(source.Lab!), "Scan 输出电压 8 8.05 V").ApplyProduct("Scan");
        Publisher.Publish(home, "Matrix", 1, source with { Lab = newer.Text() }, default);
        Publisher.Export(home, "Matrix", 2, second);
        Require(lib.Read().Single().Method != LabPlan.Parse(RunPackage.Open(first).Release.Source.Lab!).Library[1].Method, "frozen item");
        Directory.Delete(home, true);
        foreach (var (file, low, passCount, prefix) in new[] { (first, 7.9, 3, "ONE"), (second, 8.0, 0, "TWO") })
        {
            var archive = FrozenChecks.Batch(file, Path.Combine(root, "run"), prefix, args.Contains("--published"), 1);
            var rows = archive.SearchAsync(prefix).Result.Rows;
            Require(rows.Length == 4 && rows.Count(r => r.Verdict == TestVerdict.Pass) == passCount, prefix);
            foreach (var row in rows)
            {
                var evidence = archive.ReadAsync(row.Key).Result;
                var data = ScriptBench.Measurements(evidence.Run)[1];
                Require(evidence.ReportVerified && data.Unit == "V" && data.Low == low, "snapshot evidence");
            }
        }
        Console.WriteLine("Library copy, transaction rollback, V1 3/4 pass and V2 0/4 pass with eight verified reports.");
    }
}
