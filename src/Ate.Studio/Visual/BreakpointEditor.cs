using System.Globalization;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private static readonly string[] Comparisons = ["始终暂停", "输入 ≥", "输入 ≤", "输入 >", "输入 <"];

    private static string Describe(VisualBreakpoint point) => point.Comparison == 0 ? Comparisons[0] :
        $"{Comparisons[point.Comparison]} {N(point.Threshold)}";

    private void ChangeStop(Action change)
    {
        if (!EditStops) return;
        void Apply()
        {
            change();
            UpdateMarkers();
            if (DebugPanel != null) ShowPoints();
            else if (Project.Blocks.FirstOrDefault(b => b.Id == Selected) is { } selected) Inspect(selected);
        }
        if (Busy) Apply();
        else Guard(Apply);
    }

    private void SetBreakpoint(string id, VisualBreakpoint point)
    {
        if (RemoteSelected && _breakpoints.Count >= 64 && !_breakpoints.ContainsKey(id))
        { Status = "远程调试最多支持 64 个断点"; return; }
        _breakpoints[id] = point;
    }

    private void ToggleBreakpoint(string id) => ChangeStop(() =>
    {
        if (!_breakpoints.Remove(id)) SetBreakpoint(id, new(0,0));
    });

    private void FocusBreakpoint()
    {
        if (!EditStops) return;
        if (DebugPanel is { } inspector)
        {
            if (Project.Blocks.FirstOrDefault(b => b.Id == Selected) is not { } target ||
                !VisualBreakpoint.HasScalarInput(target))
            {
                Status = "此步骤没有可比较的标量输入，请用 F9 切换普通断点。";
                return;
            }
            if (!inspector.RulePane.Visible)
            {
                var form = new Panel { Padding = new(12), Spacing = 10 };
                form.Add(StudioUi.Text("断点条件",17), StudioUi.Text($"{target.Title}    ·    {target.Id}"),
                    Hint("在步骤执行前比较输入值或当前遍历点。"));
                BreakpointEditor(form, target, inspector.CloseRule);
                form.Add(StudioUi.Command("取消", inspector.CloseRule));
                inspector.OpenRule(form);
            }
        }
        var view = DebugPanel?.RuleView ?? Shell.Find<ScrollViewer>("Inspector");
        if (view.Content is not Panel panel) return;
        var field = panel.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<ComboBox>())
            .FirstOrDefault(c => c.Items == Comparisons);
        if (field == null) { Status = "此步骤没有可比较的标量输入，请用 F9 切换普通断点。"; return; }
        view.BringIntoView(field);
        field.Context?.TryFocus(field);
    }

    private void DebugProperties(Panel panel, Block b)
    {
        BreakpointEditor(panel, b);
        RecentValues(panel);
    }

    private void ToggleWatch(string id)
    {
        if (!EditStops) return;
        void Toggle()
        {
            if (_watched.Remove(id)) return;
            if (RemoteSelected && _watched.Count >= 32) { Status = "远程调试最多支持 32 个监视变量"; return; }
            _watched.Add(id);
        }
        if (DebugPanel != null) Toggle();
        else ChangeStop(Toggle);
    }

    private void BreakpointEditor(Panel panel, Block b, Action? close = null)
    {
        bool enabled = _breakpoints.TryGetValue(b.Id, out var stop);
        bool scalar = VisualBreakpoint.HasScalarInput(b);
        var comparison = new ComboBox
        {
            Items = Comparisons, SelectedIndex = stop?.Comparison ?? 0, ToolTipText = "执行前比较输入值或当前遍历点"
        };
        var threshold = new TextBox { Text = N(stop?.Threshold ?? 0),
            IsEnabled = comparison.SelectedIndex > 0, ToolTipText = "断点阈值" };
        if (scalar)
        {
            var rule = new Grid { ColumnSpec = "*,*", ColumnSpacing = 4, Height = 32 };
            Grid.SetColumn(threshold, 1);
            rule.Add(comparison, threshold);
            comparison.SelectionChanged += (_, _) => threshold.IsEnabled = comparison.SelectedIndex > 0;
            panel.Add(rule);
        }
        void Apply()
        {
            int op = scalar ? comparison.SelectedIndex : 0;
            double limit = 0;
            if (op > 0 && (!double.TryParse(threshold.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out limit) ||
                !double.IsFinite(limit)))
            {
                Status = "请输入有限的断点阈值";
                threshold.Context?.TryFocus(threshold);
                return;
            }
            ChangeStop(() => SetBreakpoint(b.Id, new(op, limit)));
            if (_breakpoints.ContainsKey(b.Id)) close?.Invoke();
        }
        if (!enabled || scalar)
        {
            string label = enabled ? "更新断点条件" : "设置断点";
            panel.Add(close == null ? Row(label, Apply) : StudioUi.Command(label, Apply, true));
        }
        if (enabled)
        {
            void Remove() { ChangeStop(() => _breakpoints.Remove(b.Id)); close?.Invoke(); }
            panel.Add(close == null ? Row("移除断点", Remove) : StudioUi.Command("移除断点", Remove));
        }
        if (close == null && !b.Wave && b.HasOutput)
            panel.Add(Row(_watched.Contains(b.Id) ? "移除监视" : "监视变量", () => ToggleWatch(b.Id)));
    }

    private void WatchValues(Panel panel)
    {
        if (_watched.Count == 0) return;
        panel.Add(Section($"工位 {DisplayStation}   变量监视"));
        foreach (var b in Project.Blocks.Where(b => _watched.Contains(b.Id))) Reading(panel, b);
    }

    private void RecentValues(Panel panel)
    {
        if (_variables.Keys.All(_watched.Contains)) return;
        panel.Add(Section("工位 " + DisplayStation + "   最近值"));
        foreach (var b in Project.Blocks.Where(b => _variables.ContainsKey(b.Id) && !_watched.Contains(b.Id)))
            Reading(panel,b);
    }

    private void Reading(Panel panel, Block b)
    {
        string reading = _variables.TryGetValue(b.Id, out var value) ? $"{value:G7} {b.Unit}" : "等待执行";
        panel.Add(new TextBlock { Text = $"{b.Id}    {reading}", ToolTipText = b.Title,
            Wrap = false, ScrollOnOverflow = true, Margin = new(7,1) });
    }
}
