using System.Globalization;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private static readonly string[] Operators = ["", "≥", "≤", ">", "<"];

    private static string BreakpointSource(Block b) => b.Loop ? "遍历点" : b.Input == "" ? "设定值" : "输入";

    private string BreakpointUnit(Block b) => b.Kind == BlockKind.Wait ? "ms" : b.Input == "" ? b.Unit :
        Project.Blocks.FirstOrDefault(n => n.Id == b.Input)?.Unit ?? "";

    private static string Comparison(Block b, int op) => op == 0 ? "始终暂停" : $"{BreakpointSource(b)} {Operators[op]}";

    private string Describe(Block b, VisualBreakpoint point) => point.Comparison == 0 ? "始终暂停" :
        $"{Comparison(b, point.Comparison)} {N(point.Threshold)} {BreakpointUnit(b)}".TrimEnd();

    private string BreakpointHint(Block b, bool scalar)
    {
        if (!scalar) return b.Kind is BlockKind.Read or BlockKind.Retest
            ? "本次读数在执行后产生。要按读数暂停，请在使用它的后续步骤设置条件。"
            : "此步骤执行前没有可比较的数值，只能设置普通断点。";
        var unit = BreakpointUnit(b);
        if (b.Loop) return $"执行前比较当前遍历点  {unit}".TrimEnd();
        if (b.Input != "") return $"执行前比较输入  {b.Input}  {unit}".TrimEnd();
        return $"执行前比较设定值  {N(b.Value)} {unit}".TrimEnd();
    }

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

    private void OpenBreakpointEditor()
    {
        if (!EditStops) { Status = "请在空闲或暂停时编辑断点。"; return; }
        if (DebugPanel is { } inspector)
        {
            if (inspector.RulePane.Visible)
            {
                Status = "请先提交或取消正在编辑的断点。";
                return;
            }
            var target = Project.Blocks.Single(b => b.Id == Selected);
            var form = new Panel { Padding = new(12), Spacing = 10 };
            var field = BreakpointEditor(form, target, inspector.CloseRule);
            inspector.OpenRule(form);
            field?.Context?.TryFocus(field);
            return;
        }
        Guard(() =>
        {
            if (_window == null || Project.Blocks.FirstOrDefault(b => b.Id == Selected) is not { } target) return;
            var form = new Panel { Spacing = 12 };
            var dialog = new ContentDialog
            {
                AccessibleName = "编辑断点", CornerRadius = 8, PrimaryButtonText = "", SecondaryButtonText = "",
                PreferredSize = new(428, 240), Content = form
            };
            var field = BreakpointEditor(form, target, dialog.Dismiss);
            _ = dialog.ShowOverlayAsync(_window);
            if (field != null) _window.Context.TryFocus(field);
        });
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

    private Control? BreakpointEditor(Panel panel, Block b, Action? close = null)
    {
        bool enabled = _breakpoints.TryGetValue(b.Id, out var stop);
        bool scalar = VisualBreakpoint.HasScalarInput(Project, b);
        string hint = BreakpointHint(b, scalar);
        var message = StudioUi.Text(hint, 14, StudioUi.Muted);
        if (close != null)
        {
            var name = StudioUi.Text($"{b.Title}    ·    {b.Id}", 16, StudioUi.Ink, false);
            name.ToolTipText = name.Text;
            name.ScrollOnOverflow = true;
            panel.Add(StudioUi.Text("编辑断点", 18, StudioUi.Ink), name);
        }
        panel.Add(message);
        var comparison = new ComboBox
        {
            Items = Operators.Select((_, i) => Comparison(b, i)).ToArray(),
            SelectedIndex = stop?.Comparison ?? 0, ToolTipText = hint, AccessibleName = "断点条件"
        };
        double initial = stop is { Comparison: > 0 } ? stop.Threshold : b.Input == "" && !b.Loop ? b.Value : 0;
        var threshold = new TextBox { Text = N(initial),
            IsEnabled = comparison.SelectedIndex > 0, ToolTipText = "断点阈值", AccessibleName = "断点阈值" };
        if (scalar)
        {
            var rule = StudioUi.Columns("*,*", comparison, threshold);
            rule.Height = 32;
            void ClearError() { message.Text = hint; message.Foreground = StudioUi.Muted; }
            comparison.SelectionChanged += (_, _) => { threshold.IsEnabled = comparison.SelectedIndex > 0; ClearError(); };
            threshold.Observe(TextBox.TextProperty, _ => ClearError());
            panel.Add(rule);
        }
        void Apply()
        {
            int op = scalar ? comparison.SelectedIndex : 0;
            double limit = 0;
            if (op > 0 && (!double.TryParse(threshold.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out limit) ||
                !double.IsFinite(limit)))
            {
                message.Text = "请输入有限的断点阈值";
                message.Foreground = StudioUi.Danger;
                threshold.Context?.TryFocus(threshold);
                return;
            }
            ChangeStop(() =>
            {
                SetBreakpoint(b.Id, new(op, limit));
                if (_breakpoints.ContainsKey(b.Id)) close?.Invoke();
                else { message.Text = Status; message.Foreground = StudioUi.Danger; }
            });
        }
        void Remove() => ChangeStop(() =>
        {
            _breakpoints.Remove(b.Id);
            close?.Invoke();
        });
        string label = enabled ? "更新断点条件" : "设置断点";
        if (close == null)
        {
            if (!enabled || scalar) panel.Add(Row(label, Apply));
            if (enabled) panel.Add(Row("移除断点", Remove));
            if (!b.Wave && b.HasOutput)
                panel.Add(Row(_watched.Contains(b.Id) ? "移除监视" : "监视变量", () => ToggleWatch(b.Id)));
            return null;
        }
        threshold.KeyDown += (_, e) =>
        {
            if (!e.Handled && e.IsDown && e.Key == (int)SimpleSharp.Gui.Key.Enter && threshold.PreeditText.Length == 0)
            { e.Handled = true; Apply(); }
        };
        var save = StudioUi.Command(label, Apply, true);
        var remove = StudioUi.Command("移除断点", Remove);
        remove.Foreground = StudioUi.Danger;
        var cancel = StudioUi.Command("取消", close);
        if (DebugPanel == null)
        {
            var actions = StudioUi.Bar(8);
            actions.HorizontalAlignment = Alignment.End;
            if (enabled) actions.Add(remove);
            actions.Add(cancel);
            if (!enabled || scalar) actions.Add(save);
            panel.Add(actions);
        }
        else
        {
            if (!enabled || scalar) panel.Add(save);
            if (enabled) panel.Add(remove);
            panel.Add(cancel);
        }
        return scalar ? comparison : enabled ? cancel : save;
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
