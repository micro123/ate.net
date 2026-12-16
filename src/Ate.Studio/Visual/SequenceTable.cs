using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    internal static string Summary(Block b) => b.Kind switch
    {
        BlockKind.Sweep => b.Values + " " + b.Unit,
        BlockKind.IfFail => "超限时执行",
        BlockKind.IfPass => "合格时执行",
        BlockKind.Break => "结束本轮遍历",
        BlockKind.Group => "按顺序执行",
        BlockKind.Read => b.Device == "" ? "直流电压 (V)" : b.Device,
        _ when b.Judge => $"{N(b.Low)} … {N(b.High)} {b.Unit}",
        _ => (b.Input == "" ? N(b.Value) : "变量") + " " + b.Unit
    };

    private Panel SequenceTable()
    {
        var list = new Panel();
        var nodes = Project.Blocks.ToDictionary(x => x.Id);
        var depth = new Dictionary<string, int> { [""] = -1 };
        Grid Line(int indent, params string[] cells)
        {
            var row = new Grid { ColumnSpec = "52,2.4*,1.6*,2*,1.3*", Height = 40 };
            for (int i = 0; i < cells.Length; i++)
            {
                var text = new TextBlock
                {
                    Text = cells[i], Wrap = false, ScrollOnOverflow = true,
                    VerticalContentAlignment = Alignment.Center,
                    Foreground = Color.FromRgb(i == 1 ? 0x152B3Eu : 0x445F78u),
                    Margin = new(12 + (i == 1 ? indent : 0), 0, 6, 0)
                };
                Grid.SetColumn(text, i);
                row.Add(text);
            }
            return row;
        }
        list.Add(new Border { Padding = new(1,0,1,0), Child = Line(0, "序号", "测试步骤", "输入来源", "参数 / 规格", "输出变量"),
            BackgroundColor = Color.FromRgb(0xEAF0F6) });
        int index = 0;
        foreach (var b in Project.Blocks)
        {
            depth[b.Id] = depth[b.Parent] + 1;
            bool active = b.Id == Selected;
            var button = Row("", () => Guard(() => Select(b.Id)), active);
            button.Padding = Thickness.Zero;
            button.Height = 40;
            button.HorizontalContentAlignment = Alignment.Stretch;
            button.Content = Line(Math.Min(depth[b.Id], 4) * 14, (++index).ToString("D2"),
                b.Title, nodes.GetValueOrDefault(b.Input)?.Title ?? "—", Summary(b), b.Id);
            if (!active && index % 2 == 0) button.NormalColor = button.BorderColor = Color.FromRgb(0xF5F8FB);
            list.Add(button);
        }
        if (index == 0)
            list.Add(new TextBlock { Text = "从节点工具箱添加第一步，或在工具栏载入示例。", Margin = new(18) });
        return list;
    }
}
