using SimpleSharp.Gui;

namespace Ate.Controls;

public static class DesktopLayout
{
    public static Size MinimumSize => new(800, 480);

    public static (int Width, int Height) LaunchSize(Application app)
    {
        if (app.TryGetScreenGeometryAt(new(0, 0), out var screen)) return LaunchSize(screen);

        // Wayland exposes outputs but no global desktop coordinates or work area.
        var output = app.Outputs.FirstOrDefault(o => o.Primary == StateValue.Yes) ?? app.Outputs.FirstOrDefault();
        return output == null ? (1920, 1080) : LaunchSize(new ScreenGeometry(default,
            new(0, 0, (int)output.PixelSize.Width, (int)output.PixelSize.Height), default, Math.Max(1, output.Scale)));
    }

    internal static (int Width, int Height) LaunchSize(ScreenGeometry screen)
    {
        var area = screen.WorkArea is { Width: > 0, Height: > 0 } ? screen.WorkArea : screen.Monitor;
        if (screen.Scale <= 0 || area.Width <= 0 || area.Height <= 0) return (1920, 1080);
        int width = Math.Min((int)(1920 / screen.Scale), (int)(area.Width / screen.Scale) - 24);
        int height = Math.Min((int)(1080 / screen.Scale), (int)(area.Height / screen.Scale) - 64);
        return (Math.Max((int)MinimumSize.Width, width), Math.Max((int)MinimumSize.Height, height));
    }
}
