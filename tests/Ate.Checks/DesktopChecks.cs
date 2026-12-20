using Ate;
using Ate.Controls;
using Ate.Runner;
using Ate.Views;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void CheckIcon(Button button, string? expected = null)
    {
        var group = (Panel)button.Content!;
        var image = (Image)group.Children[0];
        var text = (TextBlock)group.Children[1];
        Check(button.WindowBounds.Width > 0 && image.Bitmap is { Width: 48, Height: 48 } &&
            image.WindowBounds.X >= button.WindowBounds.X && image.WindowBounds.Right <= text.WindowBounds.X &&
            text.WindowBounds.Width > 0 && text.WindowBounds.Right <= button.WindowBounds.Right + 1 &&
            text.Text == button.Text && text.Foreground == button.Foreground &&
            (expected == null || image.Bitmap == DesktopIcons.Bitmap(expected)),
            $"icon or label {button.Name} {button.Text} {button.WindowBounds} {image.WindowBounds} {text.WindowBounds}");
    }

    public static void Desktop(string root, string output, string[] args)
    {
        // TestSession.Start uses an OS-decorated host. Exercise the actual borderless window too.
        using var app = new Application(BackendKind.Offscreen) { Theme = ConsoleBindings.StudioTheme() };
        void Present(GuiWindow window, DslComponent view, int width, int height, string? capture = null)
        {
            window.RequestResize(width, height);
            Check(app.RunFrames(window, 3) == 3, "present desktop");
            var bar = view.Find<WindowTitleBar>("Chrome");
            var close = bar.Children.OfType<Button>().Single(b => b.Name == "WindowClose");
            bool palette = view is RunnerWindow
                ? bar.BackgroundColor == Color.FromRgb(0x112C43) && bar.Foreground == Color.White &&
                    bar.Children.OfType<Button>().All(button => button.Foreground == bar.Foreground)
                : bar.BackgroundColor == app.Theme.Surface && bar.Foreground == app.Theme.Foreground;
            Check(window.TitleBarStatus is { CandidateCount: 1, Admission: TitleBarAdmission.Unsupported or TitleBarAdmission.Active } &&
                palette &&
                bar.WindowBounds.Width == width && close.WindowBounds.Right == width && close.WindowBounds.Width >= 32,
                $"single title bar {width}: {window.TitleBarStatus} {close.WindowBounds}");
            foreach (var child in bar.Children.Where(c => c.Visible && c != close))
                Check(child.WindowBounds.Right <= close.WindowBounds.X + 1, "overlapping close button " + child.Name);
            if (capture == null || !args.Contains("--capture")) return;
            using var file = File.Create(Path.Combine(output, capture + "-titlebar.png"));
            PngImage.Write(file, width, height, window.CapturePixels());
        }

        var project = VisualExamples.LoadSweep();
        string source = Path.Combine(root, "LoadSweep.atevis");
        project.Save(source);
        using (var studio = new GuiWindow(app, "Studio", 1440, 900, WindowStyle.Resizable))
        {
            var desk = new VisualDesk(root, app.Dispatcher);
            studio.Mount(desk.Shell);
            // An earlier close subscriber can run after Mount has released the view,
            // before the desk receives its own Closed notification.
            studio.Closed += (_, _) => desk.CloseData();
            desk.AttachWindow(studio);
            desk.OpenInitialProject(source);
            Present(studio, desk.Shell, 1440, 900, "studio");
            Check(desk.Project.Name == project.Name, "open sample");
            app.Theme = ConsoleBindings.StudioTheme(teal: true);
            Present(studio, desk.Shell, 1024, 600);
            var menu = desk.Shell.Find<MenuBar>("Menus");
            Check(WindowTitleBar.GetHitMode(menu) == TitleBarHitMode.Client &&
                menu.WindowBounds.Right < desk.Shell.Find<TextBlock>("HeaderProject").WindowBounds.X, "menu drag exclusion");
            CheckIcon(desk.Shell.Find<Button>("New"), "new");
            CheckIcon(desk.Shell.Find<Button>("Scripts"), "scripts");
            Check(desk.Shell.Find<Button>("New").Foreground == app.Theme.Foreground, "light toolbar foreground");
            var toolbar = desk.Shell.Find<Toolbar>("MainBar");
            foreach (int width in new[] { 1200, 1199, 1110, 1109, 1024, 1023, 1000, 999, 918, 917, 830, 829, 800, 1024, 1280 })
            {
                Present(studio, desk.Shell, width, 600);
                foreach (var command in toolbar.Commands.OfType<Button>().Where(button => button.Visible))
                    Check(!command.WindowBounds.IsEmpty && command.WindowBounds.Right <= toolbar.WindowBounds.Right,
                        $"toolbar command {command.Name} at {width}: {command.WindowBounds}");
                if (width >= 830) CheckIcon(desk.Shell.Find<Button>("Publish"), "publish");
                if (width >= 1000) CheckIcon(desk.Shell.Find<Button>("Example"), "example");
                if (width >= 918) CheckIcon(desk.Shell.Find<Button>("Scripts"), "scripts");
            }
            Present(studio, desk.Shell, 800, 480);
            var title = desk.Shell.Find<TextBlock>("HeaderProject");
            var status = desk.Shell.Find<TextBlock>("Header");
            // Offscreen reserves only Close. Allow for the other two desktop buttons here.
            float reserve = desk.Shell.Find<WindowTitleBar>("Chrome").ButtonWidth * 2;
            Check(title.WindowBounds.Width >= 120 + reserve && title.WindowBounds.Right < status.WindowBounds.X &&
                status.Text == "仅仿真" && status.WindowBounds.Width < 100,
                $"compact project heading {title.WindowBounds} {status.WindowBounds}");
        }

        app.Theme = ConsoleBindings.StudioTheme();
        using (var scripts = new GuiWindow(app, "Scripts", 1280, 720, WindowStyle.Resizable))
        {
            var model = new ConsoleViewModel(root, app.Dispatcher);
            var shell = new StudioShell(model);
            scripts.Mount(shell);
            using var dock = new StudioDock(shell, scripts);
            model.OpenStudio();
            Present(scripts, shell, 1280, 720, "scripts");
            CheckIcon(shell.Find<Button>("StepKey"), "into");
            CheckIcon(shell.Find<Button>("OverKey"), "over");
            CheckIcon(shell.Find<Button>("OutKey"), "out");
            CheckIcon(shell.Find<Button>("ExportKey"), "export");
            Present(scripts, shell, 800, 480);
            Check(shell.Find<MenuBar>("Menus").WindowBounds.Right < shell.Find<TextBlock>("ScriptCaption").WindowBounds.X, "script menu");
            model.ShutdownAsync().GetAwaiter().GetResult();
        }
        app.Theme = ConsoleTheme.Value;
        using (var console = new GuiWindow(app, "Operator", 800, 480, WindowStyle.Resizable))
        {
            var model = new ConsoleViewModel(root, app.Dispatcher);
            var view = new OperatorConsole(model);
            console.Mount(view);
            using var bindings = ConsoleBindings.Attach(console, view);
            Present(console, view, 800, 480, "operator");
            CheckIcon(view.Find<Button>("HistoryKey"), "history");
            CheckIcon(view.Find<Button>("StartKey"), "play");
            CheckIcon(view.Find<Button>("ReviewKey"), "report");
            Check(view.Find<TextBlock>("ConsoleCaption").WindowBounds.Right < view.Find<Button>("HistoryKey").WindowBounds.X &&
                view.Find<Button>("ExitKey").WindowBounds.Right < 800, "operator compact commands");
            model.ShutdownAsync().GetAwaiter().GetResult();
        }

        app.Theme = RunnerTheme.Value;
        using (var runner = new GuiWindow(app, "Runner", 1080, 680, WindowStyle.Resizable))
        {
            var model = new RunnerModel(app.Dispatcher, root);
            var view = new RunnerWindow(model);
            runner.Mount(view);
            using var bindings = new RunnerBindings(runner, view);
            model.Load(RunPackage.Publish(root, project));
            Check(model.Loaded, "load package " + model.Status);
            model["A"].Serial = "DC5-001"; model["B"].Serial = "DC5-002"; model["C"].Serial = "DC5-003"; model["D"].Serial = "DC5-004";
            Present(runner, view, 1080, 680, "runner");
            model.StartText = "确认并启动四工位测试";
            model.Caption = "直流电源自动检查与负载扫描  /  产品测试与复核操作台";
            Present(runner, view, 800, 480);
            Check(view.Find<Border>("Logo").WindowBounds.X >= 10 &&
                view.Find<TextBlock>("Brand").WindowBounds.Right < view.Find<TextBlock>("PackageCaption").WindowBounds.X &&
                view.Find<TextBlock>("PackageCaption").WindowBounds.Right < view.Find<TextBlock>("SourceMode").WindowBounds.X,
                "runner narrow caption");
            foreach (string key in new[] { "BrowseKey", "StartKey", "ReportKey", "StopKey", "MonitorKey" })
                CheckIcon(view.Find<Button>(key));
            Check(view.Find<Button>("StartKey").Foreground == Color.White, "primary foreground");
            Check(model.Preparing && model.StopText == "放弃准备", "bench prepared");
            model.Discard();
            Check(!model.Preparing && model.Ids.All(id => model[id].Serial == "") && model.StopText == "取消运行",
                "discard only before execution");
        }
        Console.WriteLine("Studio and Runner title bars, compact layout and dynamic command labels passed");
    }
}
