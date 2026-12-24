using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private string MethodSummary(Block block)
    {
        var role = Project.DeviceRoles!.Single(r => r.Id == block.Device);
        var method = role.Driver.Domain.Resolve(block.Action);
        if (block.Settings != null) return block.Device + " · " + method.Form!.Describe(block.Settings);
        if (method.WaveSlot && method.Input != null)
        {
            string? wave = block.Value == 0 ? "正弦" : role.Waveforms?.FirstOrDefault(w => w.Slot == block.Value)?.Name;
            return $"{block.Device} · 槽 {block.Value} · {wave}";
        }
        if (block.Input == "" && method.Options?.FirstOrDefault(o => o.Value == block.Value) is { } option)
            return $"{block.Device} · {option.Title} ({N(option.Value)})";
        return block.Device + (block.Unit.Length == 0 ? "" :
            block.HasOutput ? "  →  " + block.Unit : "  ·  " + (block.Input == "" ? N(block.Value) : block.Input) + " " + block.Unit);
    }

    internal string Summary(Block b) => b.Kind switch
    {
        BlockKind.Probe => b.Values + " · " + N(b.Value),
        BlockKind.Script => b.Code,
        BlockKind.Component => $"{b.Component!.Package} / {b.Component.Node}",
        BlockKind.Panel => PanelSummary(b),
        BlockKind.Device => MethodSummary(b),
        BlockKind.Report => "仅记录   " + b.Unit,
        _ when ScalarMath.Binary(b.Kind) => ScalarMath.Formula(b.Kind) + (b.Input == "" || b.InputB == null ? "   未连接" : "   " + b.Unit),
        BlockKind.Absolute => "|A|   " + b.Unit,
        BlockKind.ConvertUnit => "换算为 " + b.Unit,
        BlockKind.Sweep => b.Values + " " + b.Unit,
        BlockKind.IfFail => "超限时执行",
        BlockKind.IfPass => "合格时执行",
        BlockKind.Repeat => $"重复 {N(b.Value)} 次",
        BlockKind.Call => "重新执行子流程",
        BlockKind.Channel => b.Values == "" ? "未选通道" : b.Values + "  " + b.Unit,
        BlockKind.CrossingFrequency => "上升沿周期   Hz",
        BlockKind.DutyCycle => "高电平时间占比   %",
        BlockKind.Rms => "均方根   " + b.Unit,
        BlockKind.Span => "最大值 − 最小值   " + b.Unit,
        BlockKind.Mean => "算术平均   " + b.Unit,
        BlockKind.Window => $"[{N(b.Low)}, {N(b.High)}) ms",
        BlockKind.Inspection => $"§{PcsCatalog.Resolve(b).Method}   /   §{PcsCatalog.Resolve(b).Requirement}",
        BlockKind.Parallel => "并发执行，等待全部完成",
        BlockKind.Cleanup => "完成、取消或出错后执行",
        BlockKind.Break => "退出当前循环",
        BlockKind.Continue => "进入下一轮",
        _ when b.Condition => $"{(b.Kind == BlockKind.IfInside ? "区间内" : "区间外")} [{N(b.Low)}, {N(b.High)}] {b.Unit}",
        BlockKind.Group => "按顺序执行",
        BlockKind.Read => b.Device == "" ? "直流电压 (V)" : b.Device,
        _ when b.Judge => $"{N(b.Low)} … {N(b.High)} {b.Unit}",
        _ => (b.Input == "" ? N(b.Value) : "变量") + " " + b.Unit
    };

    private IDisposable? _treeBinding;
    private readonly HashSet<string> _collapsed = [];

    private Control SequenceTable()
    {
        if (Project.Blocks.Length == 0)
            return new TextBlock { Text = "从节点工具箱添加第一步，或在工具栏载入示例。", Margin = new(18), VerticalAlignment = Alignment.Start };

        var disabled = Project.DisabledSteps();
        var nodes = Project.Blocks.ToDictionary(b => b.Id);
        var children = Project.Blocks.ToLookup(b => b.Parent);
        var numbers = Project.Blocks.Select((b, i) => (b.Id, Number: (i + 1).ToString("D2"))).ToDictionary(x => x.Id, x => x.Number);
        var depth = new Dictionary<string, int> { [""] = -1 };
        foreach (var b in Project.Blocks) depth[b.Id] = depth[b.Parent] + 1;
        float first = Math.Max(224, 188 + depth.Values.Max() * 18);
        DataGridColumn[] Columns(float width)
        {
            // Reserve room for the vertical scrollbar in the narrow debug pane.
            // Retain horizontal scrolling below the minimum readable column widths.
            float shrink = Math.Clamp(first + 394 + 14 - width, 0, 80);
            float extra = Math.Max(0, width - first - 394);
            return [
                new("step", "测试步骤", first + extra * .36f),
                new("source", "输入来源", 124 - shrink * .4f + extra * .23f),
                new("params", "参数 / 规格", 162 - shrink * .375f + extra * .26f),
                new("output", "输出变量", 108 - shrink * .225f + extra * .15f)];
        }
        var previous = Shell.Find<ScrollViewer>("Board").Content as TreeDataGrid<string>;
        float top = previous?.VerticalOffset ?? 0, left = previous?.HorizontalOffset ?? 0;
        var tree = new TreeDataGrid<string>
        {
            ItemHeight = 36, FrozenColumnCount = 1,
            AlternatingRowBackground = Color.FromRgb(0xF5F8FB),
            ColumnDefinitions = Columns(0)
        };
        tree.Observe(Control.BoundsProperty, change =>
        {
            if (change.NewValue.Width != change.OldValue.Width)
                tree.ColumnDefinitions = Columns(change.NewValue.Width);
            if (change.NewValue.Height > 0 && (top > 0 || left > 0))
            {
                tree.VerticalOffset = top;
                tree.HorizontalOffset = left;
                top = left = 0;
            }
        });
        void Display(DataGridRow row, Block b)
        {
            var step = (StepRow)row;
            step.EndRename();
            step.Node = b;
            step.RefreshMarker();
            void Cell(int i, string value) => ((TextBlock)row.Children[i]).Text = value;
            step.NameCell.Title.Text = numbers[b.Id] + "   " + (disabled.Contains(b.Id) ? "[停用] " : "") + b.Title;
            string source = nodes.GetValueOrDefault(b.Input)?.Title ?? "—";
            if (b.Component != null)
            {
                var sources = b.Component.Inputs.Where(i => i.Source != "").Select(i => nodes.GetValueOrDefault(i.Source)?.Title ?? "缺少 " + i.Source);
                source = string.Join(" / ",sources.DefaultIfEmpty("实例参数"));
            }
            Cell(1, ScalarMath.Binary(b.Kind) ? $"{source}  /  {nodes.GetValueOrDefault(b.InputB ?? "")?.Title ?? "—"}" : source);
            Cell(2, Summary(Project.Resolve(b)));
            Cell(3, b.Kind is BlockKind.Device or BlockKind.Panel && !b.HasOutput ? "—" : b.Id);
        }
        _treeBinding = tree.Connect(children[""], b => b.Id, b => children[b.Id], b =>
        {
            var row = new StepRow(this, tree, b);
            row.NameCell.Point.Click += (_, _) =>
            {
                if (row.SelectForCommand()) ToggleBreakpoint(row.Id);
            };
            row.Add(row.NameCell);
            for (int i = 1; i < 4; i++)
                row.Add(new TextBlock { Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center });
            Display(row, b);
            return row;
        }, Display);
        foreach (var b in Project.Blocks)
            if (children.Contains(b.Id) && !_collapsed.Contains(b.Id)) tree.SetExpanded(b.Id, true);
        if (nodes.ContainsKey(Selected)) tree.SelectedKey = Selected;
        tree.ExpansionChanged += (_, _) =>
        {
            foreach (var b in Project.Blocks.Where(b => children.Contains(b.Id)))
            {
                if (tree.IsExpanded(b.Id)) _collapsed.Remove(b.Id);
                else _collapsed.Add(b.Id);
            }
        };
        tree.SelectionChanged += (_, _) =>
        {
            if (tree.SelectedKey is { } key && key != Selected && nodes.TryGetValue(key, out var b))
                SwitchSelection(b, () => tree.SelectedKey = Selected);
        };
        SequenceCommands(tree);
        return tree;
    }

    private void Inspect(Block b)
    {
        _draft = null;
        UpdateHeader();
        Selected = b.Id;
        if (DebugPanel != null) DebugPanel.AllowChanges(EditStops, Selected);
        else if (Properties(NewInspector(), b) is { } fields)
        {
            // Expanded test programs also use the tree on the Blocks page.
            // Only a real brick stack needs an inline editor.
            var board = Shell.Find<ScrollViewer>("Board");
            if (board.Content is BrickStack stack) stack.EditRow(b.Id, fields);
        }
    }
}
