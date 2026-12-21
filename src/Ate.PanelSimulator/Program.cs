using System.Globalization;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Platform;
using SimpleSharp.Gui.Rendering;

namespace Ate.PanelSimulator;

// Independent GUI fixture. No ATE engine, runtime, script, network or instrument references.
internal static class Program
{
    private const string Identity = "ate.simulation.dc-panel";

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() || args.Length != 0 || !Console.IsInputRedirected) return 2;
        // The launcher sends the handshake only after assigning this child to its kill-on-close job.
        // Without it even a suspended or abandoned launch never opens a window or a pipe.
        using var deadline = new Timer(_ => Environment.Exit(2), null, 15000, Timeout.Infinite);
        if (Console.ReadLine()?.Split(' ') is not [var id, var token] || !int.TryParse(id, out int owner) ||
            owner <= 0 || !Guid.TryParseExact(token, "N", out _)) return 2;
        deadline.Change(Timeout.Infinite, Timeout.Infinite);
        using var app = new Application(BackendKind.Win32, applicationId: Identity) { Theme = FluentThemes.Light };
        using var platform = PlatformContext.Attach(app, new() { Identity = new(Identity) });
        using var window = new GuiWindow(app, "直流监视器 · 联合仿真", 500, 318, WindowStyle.None);
        using var png = typeof(Program).Assembly.GetManifestResourceStream("Ate.Panel.png")!;
        var icon = BitmapImage.Load(png);
        platform.ForWindow(window).SetIcons(new(new PlatformImage(icon.Width, icon.Height, icon.Pixels.Span)));
        window.Content = Build(icon);
        app.RunFrames(window, 2);
        using var server = app.StartPrivateAutomationPipe("ate-panel-" + token, owner);
        new Thread(() =>
        {
            // Closing the private input stream is the normal stop request.
            Console.ReadLine();
            app.Dispatcher.TryPost(window.RequestClose);
        }) { IsBackground = true }.Start();
        app.Run(window);
        return 0;
    }

    internal static Control Build(BitmapImage icon)
    {
        static TextBlock Text(string text, float size, uint color = 0x18364D) => new()
        {
            Text = text, FontSize = size, Foreground = Color.FromRgb(color), VerticalAlignment = Alignment.Center
        };
        static Grid Row(string widths, float height, params Control[] cells)
        {
            var grid = new Grid { ColumnSpec = widths, ColumnSpacing = 10, Height = height };
            for (int i = 0; i < cells.Length; i++) Grid.SetColumn(cells[i], i);
            grid.Add(cells);
            return grid;
        }
        static Panel Reading(string label, string unit, TextBlock number) =>
            new Panel { Spacing = 1 }.Add(Text(label, 14, 0xC6D9E8), Row("*,25", 56, number, Text(unit, 19, 0xE1EBF7)));

        var volts = Text("—", 42, 0x6FF3D3);
        var amps = Text("—", 42, 0x94D5FF);
        volts.AutomationId = "voltage";
        amps.AutomationId = "current";
        var display = new Border
        {
            AutomationId = "display", AccessibleName = "读数面板", BackgroundColor = Color.FromRgb(0x102F45),
            CornerRadius = 7, Padding = new(20, 14), Height = 108,
            Child = Row("*,1,*", 80, Reading("输出电压", "V", volts), new Border { BackgroundColor = Color.FromRgb(0x416077) },
                Reading("负载电流", "A", amps))
        };
        var ready = Text("已应用", 14, 0x03715E);
        ready.AutomationId = "ready";
        ready.Visible = false;
        var input = new TextBox { AutomationId = "setpoint", AccessibleName = "设定电压", Height = 38 };
        var apply = new Button { AutomationId = "apply", Text = "应用设定", Height = 38, Foreground = Color.White,
            NormalColor = Color.FromRgb(0x09609A), BorderColor = Color.FromRgb(0x09609A) };
        var note = Text("输入 0 至 30 V，最多 6 位小数。", 14, 0x496477);
        apply.Click += (_, _) =>
        {
            if (!double.TryParse(input.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var setting) ||
                setting is < 0 or > 30 || !double.IsFinite(setting) || Math.Round(setting, 6) != setting)
            {
                ready.Visible = false;
                volts.Text = amps.Text = "—";
                note.Text = "设定无效。请输入 0 至 30 V，最多 6 位小数。";
                note.Foreground = Color.FromRgb(0xA8321F);
                return;
            }
            // Deliberate 12 mV display bias so a tighter tolerance is observable.
            volts.Text = (setting + .012).ToString("F3", CultureInfo.InvariantCulture);
            amps.Text = setting > 0 ? "0.500" : "0.000";
            note.Text = "设定 " + input.Text + " V     ·     模拟恒流负载 0.5 A";
            note.Foreground = Color.FromRgb(0x496477);
            input.Text = "";
            ready.Visible = true;
        };

        var bar = new WindowTitleBar
        {
            Name = "Chrome", BarHeight = 48, ButtonWidth = 42, ShowMaximize = false,
            BackgroundColor = Color.White, Foreground = Color.FromRgb(0x18364D)
        };
        var title = Row("30,*", 48, new Image { Bitmap = icon, Width = 30, Height = 30, VerticalAlignment = Alignment.Center },
            Text("直流监视器   /   本机仿真", 17));
        WindowTitleBar.SetHitMode(title, TitleBarHitMode.Drag);
        bar.Add(title, TitleBarArea.Center);
        ready.Margin = new(0, 0, 12, 0);
        WindowTitleBar.SetHitMode(ready, TitleBarHitMode.Drag);
        bar.Add(ready, TitleBarArea.Right);
        var body = new Border
        {
            BackgroundColor = Color.FromRgb(0xF4F8FB), Padding = new(22, 20),
            Child = new Panel { Spacing = 14 }.Add(display,
                Row("72,*,24,110", 40, Text("设定电压", 16), input, Text("V", 16), apply), note)
        };
        Grid.SetRow(body, 1);
        return new Grid { RowSpec = "auto,*" }.Add(bar, body);
    }
}
