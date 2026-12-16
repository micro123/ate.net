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
        Check(File.Exists(desk.Log), desk.Status);
        desk.Choose = () => path;
        Key("New");
        Check(desk.Project.Blocks.Length == 0, "blank");
        Key("Open");
        Check(desk.Project.Blocks.Length == 8, desk.Status);
        var table = (Panel)desk.Shell.Find<ScrollViewer>("Board").Content!;
        var row = (Grid)((Button)table.Children[1]).Content!;
        var header = (Grid)((Border)table.Children[0]).Child!;
        for (int i = 0; i < 5; i++)
            Check(Math.Abs(header.Children[i].WindowBounds.X - row.Children[i].WindowBounds.X) < 1, $"column alignment {i} {header.Children[i].WindowBounds} {row.Children[i].WindowBounds}");
        Click(table.Children[5]);
        Check(desk.Selected == "test", "select voltage limits");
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
            var rows = (Panel)desk.Shell.Find<ScrollViewer>("Board").Content!;
            var heading = (Grid)((Border)rows.Children[0]).Child!;
            foreach (var button in rows.Children.OfType<Button>())
            {
                var cells = ((Grid)button.Content!).Children;
                for (int i = 0; i < 5; i++)
                {
                    var cell = cells[i].WindowBounds;
                    var column = heading.Children[i].WindowBounds;
                    Check((i == 1 ? cell.X >= column.X : Math.Abs(cell.X - column.X) < 1) &&
                        Math.Abs(cell.X + cell.Width - column.X - column.Width) < 1 &&
                        cell.Y >= button.WindowBounds.Y && cell.Y + cell.Height <= button.WindowBounds.Y + button.WindowBounds.Height,
                        $"cell bounds {width} {i}");
                }
            }
            var output = desk.Shell.Find<TextBlock>("Log").WindowBounds;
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
