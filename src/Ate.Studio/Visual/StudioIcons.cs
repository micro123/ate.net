using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private static readonly Dictionary<string, string> Pages = new()
    {
        ["测试序列"] = "sequence", ["数值监视"] = "scope", ["流程图"] = "flow", ["积木"] = "blocks",
        ["仪器"] = "instrument", ["台架"] = "bench", ["规格库"] = "limits",
        ["数据流"] = "signal", ["操作台"] = "dashboard", ["视图设计"] = "dashboard", ["报告"] = "report", ["产品模板"] = "templates", ["检测方案"] = "sequence",
        ["工程引用"] = "templates", ["工程文件"] = "files", ["使用引导"] = "guide", ["运行历史"] = "history"
    };

    private readonly Dictionary<string, BitmapImage> _icons = [];

    private Image Icon(string name, int size)
    {
        if (!_icons.TryGetValue(name, out var bitmap))
        {
            using var source = typeof(VisualDesk).Assembly.GetManifestResourceStream($"Ate.Icons.{name}.png")
                ?? throw new InvalidDataException("缺少图标 " + name);
            _icons[name] = bitmap = BitmapImage.Load(source);
        }
        return new Image { Bitmap = bitmap, Width = size, Height = size, VerticalAlignment = Alignment.Center };
    }

    private void Decorate(Button button, string icon, bool navigation = false)
    {
        var content = new Panel { Orientation = Orientation.Horizontal, Spacing = navigation ? 9 : 4 };
        Control image = icon is "files" or "guide" or "history" ? new SymbolIcon
        {
            Symbol = icon switch { "files" => Symbol.List, "guide" => Symbol.Flag, _ => Symbol.Calendar },
            IconSize = 17, Width = 20, VerticalAlignment = Alignment.Center
        } : Icon(icon, navigation ? 20 : 18);
        content.Add(image, new TextBlock
        {
            Text = button.Text, Foreground = button.Foreground, Wrap = false, VerticalAlignment = Alignment.Center
        });
        button.Content = content;
        if (navigation) button.Height = 29;
        else button.Padding = new(2, 0);
    }

    private void ToolbarIcons()
    {
        Shell.Find<Border>("Brand").Child = Icon("scope", 26);
        foreach (string name in new[] { "New", "Open", "Save", "Check", "Scripts" })
            Decorate(Shell.Find<Button>(name), name.ToLowerInvariant());
    }
}
