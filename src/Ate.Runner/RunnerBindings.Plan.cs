using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Runner;

public sealed partial class RunnerBindings
{
    private bool _configuration;

    // Show frozen settings, never evaluate expressions or execute a driver on load.
    private void BindPlan()
    {
        _configuration = false;
        var host = _view.Find<Border>("PlanPreview");
        host.Child = null;
        if (_model.Package is not { Visual: null } package ||
            package.Release.Source.DevicePlan() is not { Sequence.Length: > 0 } lab) return;

        bool managed = package.Release.Source.CSharp;
        var content = new Panel { Spacing = 1 };
        static TextBlock Text(string text, int size, Color? ink = null) => new()
        {
            Text = text, ToolTipText = text, FontSize = size, Wrap = false, ScrollOnOverflow = true,
            Foreground = ink, VerticalAlignment = Alignment.Center
        };

        var heading = Text(managed ? $"{lab.Product}    ·    C# / DC/1" : lab.Product, 19);
        heading.Height = 32;
        content.Add(heading);
        string info = managed ? $"标称 {lab.Nominal:G7} V    ·    内阻 {lab.Resistance:G7} Ω    ·    仅限可信仿真程序集"
            : $"{lab.Routes.Length} 个仪器角色    ·    {lab.Library.Length} 个测试项定义";
        var note = Text(info, 14, RunnerTone.Neutral.Ink);
        note.Height = 28;
        note.Margin = new(0, 0, 0, 12);
        content.Add(note);

        void Row(int index, string order, string item, string argument, string range)
        {
            var row = new Grid
            {
                ColumnSpec = "48,3*,2*,3*", ColumnSpacing = 6, Padding = new(8, 0),
                Height = index == 0 ? 34 : 40
            };
            var cells = new[] { order, item, argument, range };
            for (int column = 0; column < cells.Length; column++)
            {
                var label = Text(cells[column], index == 0 ? 14 : 15,
                    index == 0 || column == 0 ? RunnerTone.Neutral.Ink : null);
                Grid.SetColumn(label, column);
                row.Add(label);
            }
            content.Add(new Border
            {
                BackgroundColor = index == 0 ? RunnerTone.Neutral.Fill :
                    index % 2 == 0 ? Color.FromRgb(0xF6F9FC) : Color.White, Child = row, Padding = new(0)
            });
        }

        Row(0, "步骤", "测试项", managed ? "负载" : "参数", managed ? "电压范围" : "规格范围");
        for (int i = 0; i < lab.Sequence.Length; i++)
        {
            var step = lab.Sequence[i];
            var item = lab.Library.FirstOrDefault(it => it.Name == step.Item);
            bool dynamic = step.Bindings is { } binding && (binding.Enabled != "" || binding.Argument != "" ||
                binding.Low != "" || binding.High != "");
            string argument = dynamic ? "动态绑定" : $"{step.Argument:G7}" + (managed ? " A" : "");
            string rule = dynamic ? "运行时计算" : $"[{step.Low:G7}, {step.High:G7}] {item?.Unit}";
            Row(i + 1, $"{i + 1:00}", step.Item, argument, step.Enabled ? rule : "已禁用");
        }

        var hint = Text(managed ? "每点测量输出电压、负载电流和输出功率" :
            "上表为台架序列，脚本还可在运行时添加测量。", 14, RunnerTone.Neutral.Ink);
        hint.Margin = new(8, 14, 0, 0);
        content.Add(hint);

        var faults = new List<string>();
        if (lab.UnseatedStation.Length > 0) faults.Add($"工位 {lab.UnseatedStation} 工装未就位");
        if (lab.FaultStation.Length > 0) faults.Add($"工位 {lab.FaultStation} " + (managed ? "电压偏低" : "注入故障"));
        if (faults.Count > 0)
        {
            string message = "仿真设置    " + string.Join("    ·    ", faults);
            content.Add(new Border
            {
                Padding = new(10, 8), Margin = new(0, 12, 0, 0), CornerRadius = 4,
                BackgroundColor = RunnerTone.Warning.Fill,
                AccessibleName = message, Child = Text(message, 15, RunnerTone.Warning.Ink)
            });
        }
        host.Child = content;
    }
}
