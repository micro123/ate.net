using Ate;
using Ate.Visual;
using SimpleSharp.Gui.Controls;

internal static partial class VisualChecks
{
    private static void StudioScrolling(string root)
    {
        using var app = new PcsWorkspace(root);
        var desk = app.Desk;
        var tools = app.View("Tools");
        var board = app.View("Board");
        float Center(ScrollViewer scroll, Control row)
        {
            app.Ui.WaitForIdle();
            scroll.VerticalOffset += row.WindowBounds.Y - scroll.WindowBounds.Y - scroll.ViewportHeight / 2;
            app.Ui.WaitForIdle();
            Check(scroll.VerticalOffset > 0, "expected a scrolled list");
            return scroll.VerticalOffset;
        }

        app.Page("设备扩展");
        Button Entry(string title) => app.Panel("Tools").Children.OfType<Button>().Single(b => b.Text == title);
        float top = Center(tools, Entry("温度采集"));
        foreach (string title in new[] { "温度采集", "直流万用表", "直流万用表" })
        {
            app.Click(Entry(title));
            Check(Entry(title).NormalColor.Equals(StudioUi.Tint) && tools.VerticalOffset == top &&
                WorkflowPage.Tree(board).OfType<TextBlock>().Any(t => t.Text == title), "extension selection " + title);
        }

        var plan = new PcsPlan().Create("Scroll");
        desk.Edit(plan, plan.Blocks[0].Id);
        app.Ui.WaitForIdle();
        app.Page("积木");
        Check(tools.VerticalOffset == 0 && board.VerticalOffset == 0, "new page starts at the top");
        Control Brick(int index) => app.Panel("Board").Children[index];
        Center(board, Brick(20));
        tools.ScrollToBottom();
        app.Ui.WaitForIdle();
        float toolTop = tools.VerticalOffset;
        var stack = board.Content;
        var palette = tools.Content;
        foreach (int i in new[] { 20, 18, 21 })
        {
            float y = Brick(i).WindowBounds.Y;
            app.Click(Brick(i));
            if (i != 21) Check(stack == board.Content && palette == tools.Content,
                "selection alone must not replace the brick stack or toolbox");
            Check(desk.Selected == plan.Blocks[i].Id && Math.Abs(Brick(i).WindowBounds.Y - y) < 1 &&
                tools.VerticalOffset == toolTop && toolTop > 0, "brick selection retains clicked header and palette");
            if (i == 18)
                WorkflowPage.Tree(Brick(i)).OfType<TextBox>().Single().Text = "Edited";
        }
        Check(desk.Project.Blocks[18].Title == "Edited", "commit inline draft when selecting another brick");
        top = board.VerticalOffset;
        app.Button("Undo");
        Check(board.VerticalOffset == top && desk.Project.Blocks[18].Title != "Edited", "undo keeps the stack position");

        app.Page("检测方案");
        Button Toggle() => app.Panel("Board").Children.OfType<Grid>().SelectMany(g => g.Children)
            .OfType<Button>().Single(b => b.Text.EndsWith("25"));
        top = Center(board, Toggle());
        var label = Toggle().Text;
        app.Click(Toggle());
        Check(board.VerticalOffset == top && Toggle().Text != label, "inspection checklist stays on the toggled row");

        app.Page("规格库");
        desk.Edit(desk.Project with { Specs = Enumerable.Range(1, 40).Select(n => new Spec("V" + n,"V",0,10)).ToArray() });
        Button SpecRow() => app.Panel("Board").Children.OfType<Button>().ElementAt(26);
        top = Center(board, SpecRow());
        app.Click(SpecRow());
        Check(board.VerticalOffset == top && app.Panel("Inspector").Children.OfType<TextBox>().First().Text == "V27",
            "select specification without jumping");
        desk.Edit(desk.Project with { Specs = [] });
        app.Ui.WaitForIdle();
        Check(board.VerticalOffset == 0, "clamp after removing rows");

        app.Page("测试序列");
        TreeDataGrid<string> Tree() => (TreeDataGrid<string>)board.Content!;
        Tree().VerticalOffset = 600;
        app.Ui.WaitForIdle();
        var prior = Tree().VerticalOffset;
        app.Click(Tree().GetRealizedItem(21)!);
        Check(prior > 0 && Tree().VerticalOffset == prior && desk.Selected == desk.Project.Blocks[21].Id,
            "tree selection keeps the viewport");
        app.Panel("Inspector").Children.OfType<TextBox>().First().Text = "New title";
        app.Click(Tree().GetRealizedItem(22)!);
        Check(Tree().VerticalOffset == prior && desk.Selected == desk.Project.Blocks[22].Id &&
            desk.Project.Blocks[21].Title == "New title", "tree draft commit keeps the viewport");
        tools.ScrollToBottom();
        app.Ui.WaitForIdle();
        app.Button("Example");
        Check(tools.VerticalOffset == 0 && Tree().VerticalOffset == 0, "new project resets editor scroll");
        var program = Ate.Simulation.ModuleExample.Sensors();
        desk.Edit(program, program.Blocks[0].Id);
        app.Page("测试序列");
        var expanded = Tree();
        var row = expanded.GetRealizedItem(2)!;
        palette = tools.Content;
        app.Click(row);
        Check(ReferenceEquals(expanded, board.Content) && expanded.GetRealizedItem(2) == row &&
            palette == tools.Content && desk.Selected == program.Blocks[2].Id &&
            app.Panel("Inspector").Children.OfType<TextBlock>().First().Text == program.Blocks[2].Title,
            "select a program preview row in place on the Blocks page");
        Console.WriteLine("Studio scroll retention checks passed");
    }
}
