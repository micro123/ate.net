using System.Diagnostics;
using Ate;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal sealed class StudioFixture : IDisposable
{
    public TestSession Session { get; }
    public ConsoleViewModel Model { get; private set; } = null!;
    public StudioShell Shell { get; private set; } = null!;
    public DockWorkspace Workspace => Shell.Find<DockLayout>("Workspace").Workspace;
    public StudioDock Dock => _dock;
    private readonly StudioDock _dock;
    private readonly string? _output;
    private int _touch;

    public StudioFixture(string root, string output, string[] args, bool lab = true, int width = 1280, int height = 720)
    {
        _output = args.Contains("--capture") ? output : null;
        Session = TestSession.Start("ATE.NET Studio", () =>
        {
            Model = new(root, Application.Current!.Dispatcher);
            Shell = new(Model);
            return Shell.Root;
        }, width, height, backend: args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen,
            initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        if (width == 1920 && height == 1080 && args.Contains("--win32"))
        {
            var window = Session.Window;
            if (!window.TryGetScreenGeometry(out var screen) ||
                !window.TrySetScreenBounds(new(screen.WorkArea.X + 40, screen.WorkArea.Y + 64, width, height)))
                throw new InvalidOperationException("Could not set 1080p physical frame.");
            Session.WaitForIdle();
            if (window.PixelSize is not { Width: 1920, Height: 1080 }) throw new Exception($"Pixel geometry {window.PixelSize}");
            Console.WriteLine($"Studio physical frame {window.PixelSize} at {window.Scale}x");
        }
        _dock = new(Shell, Session.Window);
        Model.OpenStudio(lab);
        Session.WaitForIdle();
    }

    public DslComponent Page(string id) => Shell.Find<ComponentHost>(id).MountedComponent!;

    public void Fill(string name, string text, DslComponent? page = null)
    {
        var box = (page ?? Shell).Find<TextBox>(name);
        box.Context!.TryFocus(box);
        box.Select(0, box.Text.Length);
        if (text.Length > 0) box.InsertText(text);
        else Session.PressKey(Key.Backspace);
        Session.WaitForIdle();
        if (box.Text != text) throw new InvalidOperationException($"Text edit failed {name}");
    }

    public void Click(string name, DslComponent? component = null)
    {
        var button = (component ?? Shell).Find<Button>(name);
        var rect = button.WindowBounds;
        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || rect.Width <= 0 || rect.Height <= 0)
            throw new InvalidOperationException($"Button {name} unavailable. {rect} {Model.ScriptStatus}");
        Point point = new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        Session.Touch(++_touch, TouchPhase.Down, point);
        Session.Touch(_touch, TouchPhase.Up, point);
        Session.WaitForIdle();
    }

    public void Wait(Func<bool>? pending = null)
    {
        pending ??= () => Model.Busy;
        var watch = Stopwatch.StartNew();
        while (pending() && watch.Elapsed.TotalSeconds < 45) Session.Pump(5);
        Session.WaitForIdle();
        if (pending()) throw new TimeoutException(Model.ScriptStatus);
    }

    public void Capture(string name)
    {
        if (_output == null) return;
        var size = Session.Window.PixelSize;
        using var stream = File.Create(Path.Combine(_output, name + ".png"));
        PngImage.Write(stream, (int)size.Width, (int)size.Height, Session.Screenshot());
    }

    public void Dispose()
    {
        Model.ShutdownAsync().GetAwaiter().GetResult();
        _dock.Dispose();
        Shell.Dispose();
        Session.Dispose();
    }
}
