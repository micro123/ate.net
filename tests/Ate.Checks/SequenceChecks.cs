using System.Diagnostics;
using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static class SequenceChecks
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static void Invalid(Action operation)
    {
        try { operation(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid sequence accepted");
    }

    public static void Run(string root, string output, string[] args)
    {
        var demo = Templates.Demo();
        var plan = demo with
        {
            FaultStation = "",
            Sequence = [demo.Sequence[0], demo.Sequence[1] with { Group = "main/电压" },
                demo.Sequence[2] with { Group = "main/纹波" }, demo.Sequence[3]]
        };
        var tree = new RecipeOutline(plan);
        Invalid(() => tree.Move(-2, -3, Placement.Into));
        Invalid(() => tree.Move(2, -1, Placement.Before));
        var nested = tree.Move(-4, -3, Placement.Into);
        Check(nested.Plan.Sequence[2].Group == "main/电压/纹波", "nested group");
        var moved = tree.Move(3, -1, Placement.Into);
        Check(moved.Plan.Sequence[1].Group == "setup" && moved.Plan.Sequence[1].Item == "纹波", "move to group");
        Check(new RecipeOutline(LabPlan.Blank).Nodes.Count == 0, "blank");
        var full = demo with { Sequence = Enumerable.Range(0, 64).Select(i =>
            new RecipeStep("加载", i % 3, 0, 2, "root/G" + (i % 3))).ToArray() };
        Invalid(() => (full with { Sequence = [.. full.Sequence, full.Sequence[0]] }).Validate());
        foreach (var bad in new[] { "/G", "a//b", "a/b/c/d/e", "a/.." })
            Invalid(() => (full with { Sequence = [full.Sequence[0] with { Group = bad }] }).Validate());
        var time = Stopwatch.StartNew();
        for (var i = 0; i < 100; ++i)
        {
            var span = new RecipeOutline(full);
            Check(span.Nodes[-1].Children.Count == 64 && span.Move(-2, -65, Placement.After).Index == 63, "64 spans");
        }
        Check(time.Elapsed.TotalSeconds < 2, "move budget");
        Console.WriteLine($"100 outlines and reorders of 64 rows in {time.ElapsedMilliseconds} ms");
        var home = Path.Combine(root, "author");
        var package = Path.Combine(root, "sequence.atepkg");
        var expected = tree.Move(-4, -3, Placement.Before).Plan;
        using (var f = new StudioFixture(home, output, args))
        {
            var model = f.Model;
            var session = f.Session;
            model.OpenDocument(3);
            model.ScriptSource = plan.Text();
            session.WaitForIdle();
            f.Click("TreeKey");
            var page = f.Page("RecipeView");
            void Click(string button) => f.Click(button, page);
            var grid = page.Find<TreeDataGrid<int>>("RecipeGrid");
            Check(model.SequenceOpen && grid.ItemCount == 9, $"outline {grid.ItemCount} {model.ScriptStatus}");
            var menus = f.Shell.Find<MenuBar>("Menus");
            var menuStatus = f.Shell.Find<Border>("MenuStatus").Child!;
            Check(!menus.IsEffectivelyEnabled && menuStatus.IsEffectivelyVisible, "sequence locks script menus");
            grid.SelectedKey = -2;
            Check(model.StepTitle.Contains("2 步"), model.StepTitle);
            model.StepArg = "6";
            Click("ApplyKey");
            Check(model.ScriptSource == plan.Text() && model.ScriptStatus.Contains("规格错误"), "batch rollback " + model.ScriptStatus);
            grid.SelectKeys([-2, 2]);
            Click("DisableKey");
            Check(LabPlan.Parse(model.DocumentSource(3)).Sequence.Count(s => !s.Enabled) == 2, "selection deduplication");
            Click("UndoKey");
            Check(model.DocumentSource(3) == plan.Text(), "undo group");
            grid.SelectKeys([2,3]);
            model.StepLow = "-0.1";
            Click("ApplyKey");
            Check(LabPlan.Parse(model.DocumentSource(3)).Sequence.Count(s => s.Low == -0.1) == 2, "batch limits");
            Click("UndoKey");
            f.Capture("sequence-tree");
            Rect Row(int index) => grid.GetRealizedItem(index)!.WindowBounds;
            var from = Row(5);
            var to = Row(3);
            session.Drag(from.X + 146, from.Y + 18, to.X + 146, to.Y + 4);
            session.WaitForIdle();
            Check(model.DocumentSource(3) == expected.Text(), "group drag " + model.ScriptStatus);
            grid.Context!.TryFocus(grid);
            session.PressKey(Key.Z, KeyModifiers.Ctrl);
            session.WaitForIdle();
            Check(model.DocumentSource(3) == plan.Text(), "keyboard undo");
            var row = Row(5);
            session.ClickAt(row.X + 138, row.Y + 15, PointerButton.Right);
            session.PressKey(Key.Enter);
            session.WaitForIdle();
            Check(model.DocumentSource(3) == expected.Text(), "context move up " + model.ScriptStatus);
            Click("SaveRecipe");
            Click("CloseKey");
            Check(menus.IsEffectivelyEnabled && !menuStatus.IsEffectivelyVisible, "closing sequence restores script menus");
            f.Click("OpenKey");
            f.Click("TreeKey");
            Check(!model.ScriptDirty && model.DocumentSource(3) == expected.Text(), "save and reopen");
            grid.SelectedKey = 3;
            Click("DisableKey");
            var numbers = new List<int>();
            model.RecipeExecuting += numbers.Add;
            Click("RunRecipe");
            f.Wait();
            Check(numbers.SequenceEqual([0, 1, 2, 4]) && model.ScriptStatus.Contains("Pass"),
                string.Join(",", numbers) + model.ScriptOutput);
            f.Capture("sequence-execution");
            Click("UndoKey");
            Click("CloseKey");
            f.Click("PublishKey");
            f.Wait();
            model.ChoosePackagePath = _ => package;
            f.Click("ExportKey");
            Check(File.Exists(package), model.ScriptStatus);
        }
        Directory.Delete(home, true);
        var image = RunPackage.Open(package);
        var batch = image.RunAsync(Path.Combine(root, "runner"), [new("A","SEQ1"),new("B","SEQ2"),
            new("C","SEQ3"),new("D","SEQ4")], default).GetAwaiter().GetResult();
        foreach (var run in batch.Results)
        {
            Check(run.Verdict == TestVerdict.Pass && run.Steps.Select(s => s.Outputs["label"].Text)
                .SequenceEqual(["加载","纹波","输出电压","加载"]), "frozen order");
            Check(run.Steps.Select(s => s.Outputs["recipeNumber"].Number).SequenceEqual([1d,2d,3d,4d]), "step numbers");
        }
        var subflow = image.Release.Source with { Flow = "function* flow(){ yield* recipe('main'); }" };
        var selected = ScriptBench.RunAsync(root, subflow, "A", "SUBFLOW").Result.Result;
        Check(selected.Steps.Select(s => s.Outputs["recipeNumber"].Number).SequenceEqual([2d,3d]), "subflow descendants");
        Console.WriteLine("Tree, drag, multi-edit, undo, context menu, pointer, reopen and frozen order verified.");
    }
}
