using System.Collections.Concurrent;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;

namespace Ate.Controls;

public static class DesktopIcons
{
    private static readonly ConcurrentDictionary<string, BitmapImage> Cache = new();

    public static BitmapImage Bitmap(string name) => Cache.GetOrAdd(name, static key =>
    {
        using var stream = typeof(DesktopIcons).Assembly.GetManifestResourceStream($"Ate.Icons.{key}.png")
            ?? throw new InvalidDataException("缺少图标 " + key);
        return BitmapImage.Load(stream);
    });

    public static Image Create(string name, int size) => new()
    {
        Bitmap = Bitmap(name), Width = size, Height = size, VerticalAlignment = Alignment.Center
    };

    public static Image Command(DslComponent view, string key, string name, bool iconOnly = false, int size = 18, int spacing = 4)
    {
        var button = view.Find<Button>(key);
        button.Padding = new(2, 0);
        return Attach(button, name, size, spacing, iconOnly);
    }

    // Keep Button.Text as the command name for accessibility, shortcuts and toolbar overflow.
    public static Image Attach(Button button, string name, int size = 18, int spacing = 4, bool iconOnly = false)
    {
        var icon = Create(name, size);
        icon.Tint = button.IsEnabled ? Color.White : Color.White.WithAlpha(105);
        button.Observe(Control.IsEnabledProperty, e => icon.Tint = e.NewValue ? Color.White : Color.White.WithAlpha(105));
        if (iconOnly) button.Content = icon;
        else
        {
            var label = new CommandText
            {
                Text = button.Text, Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center
            };
            button.Observe(Button.TextProperty, e => label.Text = e.NewValue);
            button.Content = new IconLabel { Orientation = Orientation.Horizontal, Spacing = spacing }.Add(icon, label);
        }
        return icon;
    }

    private sealed class CommandText : TextBlock
    {
        protected override Color ResolveForeground(Theme? theme) => !IsEffectivelyEnabled && theme != null
            ? theme.Get(Theme.Keys.DisabledOnAccent) : base.ResolveForeground(theme);
    }

    // A user's long operation name must scroll inside the space left by its icon.
    private sealed class IconLabel : Panel
    {
        protected override Size OnMeasure(Size available)
        {
            var image = Children[0].Measure(available);
            var text = Children[1].Measure(new(Math.Max(0, available.Width - image.Width - Spacing), available.Height));
            return new(image.Width + Spacing + text.Width, Math.Max(image.Height, text.Height));
        }
    }
}
