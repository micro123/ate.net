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
        if (args.Contains("--capture"))
        {
            using var file = File.Create("build/validation/visual.png");
            PngImage.Write(file, 1440, 900, ui.Screenshot());
        }
        var tools = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
        Click(tools.Children[0]);
        Check(desk.Project.Blocks.Length == 9, desk.Status);
        Key("Undo");
        Check(desk.Project.Blocks.Length == 8, "undo");
        Key("Redo");
        Check(desk.Project.Blocks.Length == 9, "redo");
        Key("Undo");
    }
}
