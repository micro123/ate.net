using System.Runtime.InteropServices;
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint after, string? className, string title);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, uint message, nint wparam, nint lparam);

    internal static nint FixtureWindow(int processId, string title)
    {
        // A fixture can have hidden helper windows. Match the automation target, not MainWindowHandle.
        nint hwnd = 0;
        while ((hwnd = FindWindowExW(0, hwnd, null, title)) != 0)
            if (GetWindowThreadProcessId(hwnd, out var pid) != 0 && pid == processId) return hwnd;
        throw new InvalidOperationException("Missing test window " + title);
    }

    private static void CheckWin32Title(GuiWindow window, WindowTitleBar chrome)
    {
        var hwnd = FixtureWindow(Environment.ProcessId, window.Title);
        Check(window.TitleBarStatus.Admission == TitleBarAdmission.Active,
            $"Win32 title for {window.Title}: {window.TitleBarStatus}");
        Check(window.TryGetScreenGeometry(out var geometry), "Win32 geometry");
        int Hit(float x, float y)
        {
            int sx = geometry.Client.X + (int)MathF.Round(x * geometry.Scale);
            int sy = geometry.Client.Y + (int)MathF.Round(y * geometry.Scale);
            return (int)SendMessageW(hwnd, 0x84, 0, (sx & 0xffff) | (sy << 16)); // WM_NCHITTEST
        }
        Check(Hit(28, chrome.BarHeight / 2) == 2, "HTCAPTION on " + window.Title);
        foreach (var button in chrome.Children.OfType<Button>().Where(b => b.IsEffectivelyVisible))
        {
            var area = button.WindowBounds;
            int hit = Hit(area.X + area.Width / 2, area.Y + area.Height / 2);
            Check(hit == (button.Name == "WindowMaximize" ? 9 : 1),
                $"Win32 hit {hit} on {window.Title} / {button.Name}");
        }
        Check(chrome.Children.Single(c => c.Name == "WindowMaximize").IsEffectivelyVisible ==
            (window.Style == WindowStyle.Resizable), "maximize visibility " + window.Title);
    }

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
        bool native = args.Contains("--win32");
        using var app = new Application(native ? BackendKind.Win32 : BackendKind.Offscreen, renderer: RendererKind.Software)
            { Theme = ConsoleBindings.StudioTheme() };
        void Capture(GuiWindow window, string? name)
        {
            if (name == null || !args.Contains("--capture")) return;
            using var file = File.Create(Path.Combine(output, name + (native ? "-win32" : "") + "-titlebar.png"));
            PngImage.Write(file, (int)window.PixelSize.Width, (int)window.PixelSize.Height, window.CapturePixels());
        }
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
            if (native) CheckWin32Title(window, bar);
            Capture(window, capture);
        }
        void Float(GuiWindow owner, DslComponent shell, string workspaceName, string id, string name)
        {
            var dock = shell.Find<DockLayout>(workspaceName).Workspace;
            var item = dock.FindItem(id)!;
            var content = item.Content;
            Check(dock.Float(id).Succeeded, "detach " + id);
            var child = owner.OwnedWindows.Single();
            app.RunFrames(child, 3);
            var chrome = WorkflowPage.Tree(child.Content!).OfType<WindowTitleBar>().Single();
            Check(child.TitleBarStatus is { CandidateCount: 1, Admission: TitleBarAdmission.Unsupported or TitleBarAdmission.Active } &&
                chrome.WindowBounds.Y == 0 && chrome.WindowBounds.Bottom <= item.WindowBounds.Y &&
                child.Title == item.Title && chrome.ShowClose == item.CanClose &&
                child.Style == WindowStyle.Resizable && child.Context == item.Context, "docked tool bar " + id);
            if (native) CheckWin32Title(child, chrome);
            Capture(child, name);
            Check(dock.DockBack(id).Succeeded && child.IsClosed && owner.Context == item.Context &&
                ReferenceEquals(content, item.Content) && dock.Faults.Count == 0, "return " + id);
            app.RunFrames(owner, 3);
            Check(owner.TitleBarStatus.CandidateCount == 1, "main title retained " + id);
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
            Float(studio, desk.Shell, "Workspace", "output", "visual-float");
            Float(studio, desk.Shell, "DebugWorkspace", "debug-data", "debug-float");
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
            Check(title.WindowBounds.Width >= 120 + (native ? 0 : reserve) && title.WindowBounds.Right < status.WindowBounds.X &&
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
            Float(scripts, shell, "Workspace", "output", "script-float");
            CheckIcon(shell.Find<Button>("StepKey"), "into");
            CheckIcon(shell.Find<Button>("OverKey"), "over");
            CheckIcon(shell.Find<Button>("OutKey"), "out");
            CheckIcon(shell.Find<Button>("ExportKey"), "export");
            Present(scripts, shell, 800, 480);
            Check(shell.Find<MenuBar>("Menus").WindowBounds.Right < shell.Find<TextBlock>("ScriptCaption").WindowBounds.X, "script menu");
            model.ShutdownAsync().GetAwaiter().GetResult();
        }
        foreach (bool driver in new[] { false, true })
        {
            var label = driver ? "驱动开发" : "设备与通信";
            var name = driver ? "driver" : "device";
            using var window = new GuiWindow(app, label, 1280, 800, WindowStyle.Resizable);
            var shell = driver ? new DriverWorkspace(root, app.Dispatcher, (_, _) => null).Shell
                : new DeviceWorkspace(root, app.Dispatcher, _ => null).Shell;
            window.Mount(shell);
            var chrome = shell.Find<WindowTitleBar>("Chrome");
            var body = shell.Find<Border>("ToolBody");
            var caption = shell.Find<TextBlock>("ToolCaption");
            var mode = shell.Find<TextBlock>("ToolMode");
            foreach (var (width, height) in new[] { (1280, 800), (800, 480), (1920, 1080) })
            {
                Present(window, shell, width, height, width == 1920 ? null : name + (width == 800 ? "-compact" : ""));
                Check(caption.Text == label && mode.Text == "仅仿真" &&
                    WindowTitleBar.GetHitMode(caption.Parent!) == TitleBarHitMode.Drag &&
                    caption.WindowBounds.Right < mode.WindowBounds.X && caption.WindowBounds.Width >= 100 + (native ? 0 : 2 * chrome.ButtonWidth) &&
                    body.WindowBounds.Y == chrome.WindowBounds.Bottom, "tool title and commands " + label);
                var actions = WorkflowPage.Tree(body).OfType<Button>()
                    .Where(b => b.WindowBounds.Y >= body.WindowBounds.Y && b.WindowBounds.Y < body.WindowBounds.Y + 44).ToArray();
                Check(actions.Length == (driver ? 7 : 5) && actions.All(b => b.WindowBounds.Width > 0 && b.WindowBounds.Right <= width),
                    "all commands below the title " + label + " " + width);
                foreach (var action in actions) CheckIcon(action);
            }
        }

        var plan = MusicPlan();
        foreach (bool editable in new[] { false, true })
        {
            using var window = new GuiWindow(app, "Test plan", 1280, 720, WindowStyle.Resizable);
            var demo = editable ? new MusicGuiDemo(plan, new MusicGuiPlayer("player", "checks", root), app.Dispatcher, () => null) : null;
            var shell = TestPlanPreview.Create(plan, demo);
            window.Mount(shell);
            var title = shell.Find<TextBlock>("ToolCaption");
            var mode = shell.Find<TextBlock>("ToolMode");
            var body = shell.Find<Border>("ToolBody");
            var scroll = WorkflowPage.Tree(body).OfType<ScrollViewer>().Single(c => c.Name == "PlanInspector");
            var steps = WorkflowPage.Tree(body).OfType<TreeDataGrid<int>>().Single(c => c.Name == "PlanSteps");
            foreach (var (width, height, columns) in new[] { (1920, 1080, 4), (1280, 720, 3), (1024, 600, 2), (800, 480, 1) })
            {
                string? shot = (editable, width) switch
                {
                    (true, 1920) => "plan-edit-hd", (true, 1280) => "plan-edit-wide",
                    (true, 800) => "plan-edit", (false, 800) => "plan-preview", _ => null
                };
                Present(window, shell, width, height, shot);
                var controls = WorkflowPage.Tree(body).ToArray();
                var actions = controls.OfType<Button>().ToArray();
                var footer = controls.Single(c => c.Name == "PlanStatus").WindowBounds;
                var commands = controls.Single(c => c.Name == "PlanToolbar").WindowBounds;
                Check(title.Text.Contains(plan.Title!) && mode.Text == (editable ? "可编辑目标控件" : "只读") &&
                    actions.Length == (editable ? 6 : 0) && actions.Any(b => b.Name == "Pick_library") == editable,
                    "test plan mode " + width);
                Check(steps.ItemCount == 12 && steps.ColumnDefinitions!.Count == columns && steps.SelectedIndex == 3 &&
                    steps.ViewportHeight >= 12 * steps.ItemHeight && steps.ScrollableWidth < 1 &&
                    steps.GetRealizedItem(11) is { } last && last.WindowBounds.Bottom <= footer.Y &&
                    steps.WindowBounds.Right < scroll.WindowBounds.X && scroll.ScrollableHeight < 1 &&
                    commands.Bottom <= scroll.WindowBounds.Y && scroll.WindowBounds.Bottom <= footer.Y,
                    $"visible sequence, parameters and last step at {width}, scroll {steps.ScrollableWidth} / {scroll.ScrollableHeight}");
                foreach (var button in actions)
                {
                    var r = button.WindowBounds;
                    CheckIcon(button);
                    Check(r.X >= 0 && r.Y >= commands.Y && r.Right <= width && r.Bottom <= footer.Y,
                        "visible command " + button.Name);
                }
            }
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
        app.Theme = SimpleSharp.Gui.Rendering.FluentThemes.Light;
        using (var panel = new GuiWindow(app, "DC panel", 500, 318, WindowStyle.None))
        {
            panel.Content = Ate.PanelSimulator.Program.Build(DesktopIcons.Bitmap("dc-panel"));
            app.RunFrames(panel, 3);
            var bar = WorkflowPage.Tree(panel.Content).OfType<WindowTitleBar>().Single();
            var close = bar.Children.OfType<Button>().Single(b => b.Name == "WindowClose");
            Check(panel.TitleBarStatus is { CandidateCount: 1, Admission: TitleBarAdmission.Unsupported or TitleBarAdmission.Active } &&
                !bar.ShowMaximize && close.WindowBounds.Right == 500 && bar.WindowBounds.Y == 0, "fixed-size simulation title");
            foreach (var id in new[] { "display", "setpoint", "apply", "voltage", "current" })
            {
                var rect = WorkflowPage.Tree(panel.Content).Single(c => c.AutomationId == id).WindowBounds;
                Check(!rect.IsEmpty && rect.Y >= bar.WindowBounds.Bottom && rect.Right <= 500 && rect.Bottom <= 318,
                    "panel command " + id + " " + rect);
            }
            if (native) CheckWin32Title(panel, bar);
            Capture(panel, "panel");
        }
        Console.WriteLine("Studio, Runner, device, driver, test plans, panel simulator and floating title bars passed");
    }
}
