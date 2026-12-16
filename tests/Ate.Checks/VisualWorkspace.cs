using Ate;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void Workspace(string root, string[] args)
    {
        VisualDesk desk = null!;
        using var ui = TestSession.Start("Visual Studio", () =>
        {
            desk = new(root, Application.Current!.Dispatcher);
            return desk.Shell.Root;
        }, 1440, 900, backend: BackendKind.Offscreen, initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        void Click(Control c)
        {
            ui.WaitForIdle();
            var r = c.WindowBounds;
            ui.ClickAt(r.X + r.Width / 2, r.Y + r.Height / 2);
            ui.WaitForIdle();
        }
        void Key(string id) => Click(desk.Shell.Find<Button>(id));
        Key("Example");
        Check(desk.Project.Name == "LoadSweep", desk.Status);
        Key("Save");
        string path = Path.Combine(root,"visual","LoadSweep.atevis");
        Check(File.Exists(path), desk.Status);
        Key("Publish");
        Check(File.Exists(desk.LastPackage), desk.Status);
        desk.Choose = () => path;
        Key("New");
        Check(desk.Project.Blocks.Length == 0, "blank");
        Key("Open");
        Check(desk.Project.Blocks.Length == 8, desk.Status);
        TreeDataGrid<string> Table() => (TreeDataGrid<string>)desk.Shell.Find<ScrollViewer>("Board").Content!;
        DataGridRow Row(int i) => (DataGridRow)((ContainerControl)Table().GetRealizedItem(i)!).Children[0];
        var table = Table();
        Check(table.ItemCount == 8 && table.IsExpanded("fail"), "expanded tree");
        var arrow = Row(1).WindowBounds;
        ui.ClickAt(arrow.X + 10, arrow.Y + 16);
        ui.ClickAt(arrow.X + 10, arrow.Y + 16);
        ui.WaitForIdle();
        Check(table.ItemCount == 2 && !table.IsExpanded("amps"), "collapse sweep");
        ui.ClickAt(arrow.X + 10, arrow.Y + 16);
        ui.ClickAt(arrow.X + 10, arrow.Y + 16);
        ui.WaitForIdle();
        Check(table.ItemCount == 8, "expand sweep");
        Click(Row(4));
        Check(desk.Selected == "test", "select voltage limits");
        Check(desk.Log.ItemCount == 0, "fresh output");
        for (int i = 0; i < 3; i++) Key("Target");
        Key("Run");
        Check(desk.Pending.Wait(TimeSpan.FromSeconds(15)), "simulation");
        ui.WaitForIdle();
        var lines = desk.Log.Lines;
        Check(lines[0].Level == "开始" && lines[^1].Level == "失败" && lines.All(x => x.Station == "D") &&
            lines.Any(x => x.Level == "超限" && x.Message.Contains("4.92")), desk.Status);
        Check(desk.Log.GetRealizedItem(lines.Count - 1) != null, "follow last");
        if (args.Contains("--capture"))
        {
            using var file = File.Create("build/validation/visual.png");
            PngImage.Write(file, 1440, 900, ui.Screenshot());
        }
        var tools = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
        Click(tools.Children.OfType<Button>().First());
        Check(desk.Project.Blocks.Length == 9, desk.Status);
        Key("Undo");
        Check(desk.Project.Blocks.Length == 8, "undo");
        Key("Redo");
        Check(desk.Project.Blocks.Length == 9, "redo");
        Key("Undo");
        foreach (var (width,height) in new[] { (1024,600), (1280,720), (1920,1080) })
        {
            ui.Window.RequestResize(width,height);
            ui.WaitForIdle();
            var rows = Table();
            var first = Row(0).Children;
            for (int j = 1; j < rows.RealizedCount; j++)
            {
                var row = Row(j);
                for (int i = 0; i < 4; i++)
                {
                    Check(((TextBlock)row.Children[i]).Text.Length > 0, $"empty row {j} cell {i}");
                    var cell = row.Children[i].WindowBounds;
                    var column = first[i].WindowBounds;
                    Check((i == 0 ? cell.X >= column.X : Math.Abs(cell.X - column.X) < 1) &&
                        Math.Abs(cell.X + cell.Width - column.X - column.Width) < 1 &&
                        cell.Y >= row.WindowBounds.Y && cell.Bottom <= row.WindowBounds.Bottom,
                        $"cell bounds {width} {i}");
                }
            }
            var output = desk.Log.WindowBounds;
            var last = desk.Log.GetRealizedItem(desk.Log.ItemCount - 1)!.WindowBounds;
            Check(last.Bottom <= output.Bottom + 1 && last.Y >= output.Y, $"last output line {width} {last} {output}");
            var area = desk.Shell.Find<ScrollViewer>("Board").WindowBounds;
            Check(output.Y >= area.Y + area.Height && output.X >= area.X &&
                output.X + output.Width <= area.X + area.Width + 1, $"output bounds {width}");
            if (args.Contains("--capture"))
            {
                using var file = File.Create($"build/validation/visual-{width}.png");
                PngImage.Write(file, (int)ui.Window.PixelSize.Width, (int)ui.Window.PixelSize.Height, ui.Screenshot());
            }
        }
    }
}
