using Ate.Devices;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate.Views;

/// <summary>Both inspectors edit the same typed literals. No script runs while editing them.</summary>
internal static class DeviceParameterEditor
{
    internal static Func<TestValue> Add(Panel panel, DeviceForm form, TestValue initial)
    {
        var readers = new Dictionary<string, Func<string>>();
        foreach (var field in form.Fields)
        {
            var port = field.Port;
            var text = field.Text(initial);
            var name = "DeviceField_" + field.Path.Replace('.', '_');
            if (port.Kind == TestValueKind.Number)
            {
                var unit = port.Unit is "index" or "count" ? "" : " " + port.Unit;
                var box = VisualDesk.Field(panel, $"{field.Title} · {port.Minimum}–{port.Maximum}{unit}", text);
                box.Name = name;
                box.AccessibleName = field.Title;
                box.ToolTipText = field.Path + (field.Integer ? "    仅限整数" : "");
                readers[field.Path] = () => box.Text;
                continue;
            }
            bool flag = port.Kind == TestValueKind.Boolean;
            string[] choices = flag ? ["false", "true"] : [..port.Choices!];
            string[] labels = flag ? ["否", "是"] : choices.SequenceEqual(["sine","rectangle"]) ? ["正弦波","矩形波"] : choices;
            var select = VisualDesk.Options(panel, field.Title, labels, labels[Array.IndexOf(choices, text)]);
            select.Name = name;
            select.AccessibleName = field.Title;
            select.ToolTipText = field.Path;
            readers[field.Path] = () => select.SelectedIndex < 0
                ? throw new InvalidDataException("请选择" + field.Title) : choices[select.SelectedIndex];
        }
        return () => form.Build(field => field.Parse(readers[field.Path]()));
    }
}
