using System.Collections.ObjectModel;
using System.Globalization;
using Ate.Controls;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;
using static Ate.StudioUi;

namespace Ate.Views;

internal sealed class TestPlanPreview
{
    private sealed record Entry(int Key, string Title, TestStepDefinition? Step, int Number, int MainIndex)
    {
        internal ObservableCollection<Entry> Children { get; } = [];
    }

    private readonly List<Entry> _entries = [];
    private readonly TreeDataGrid<int> _tree = new()
    {
        Name = "PlanSteps", AccessibleName = "测试序列", HeaderHeight = 32, HeaderBackground = StudioUi.Canvas,
        SelectionColor = Color.FromRgb(0xCFE6FC), HoverColor = Tint, AlternatingRowBackground = Soft
    };
    private readonly ScrollViewer _inspector = new()
    {
        Name = "PlanInspector", AccessibleName = "步骤属性与用例参数", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly Border _heading = new() { Padding = new(14, 7) };
    private readonly Border _locator = new() { Padding = new(10, 7), BackgroundColor = Soft, BorderColor = Line, BorderThickness = 1 };
    private readonly Panel _target = new() { Spacing = 6, Padding = new(14, 8) };
    private readonly Border _properties = new() { Padding = new(0) };
    private readonly Panel _inputs = new();
    private readonly TestPlanDefinition _plan;
    private readonly MusicGuiDemo? _editor;
    private readonly HashSet<string> _sensitive;
    private readonly Entry _main;
    private readonly bool _hasTargets;
    private int _count;

    internal static StudioToolWindow Create(TestPlanDefinition plan, MusicGuiDemo? editor = null) =>
        new TestPlanPreview(plan, editor).Build();

    private TestPlanPreview(TestPlanDefinition plan, MusicGuiDemo? editor)
    {
        _plan = plan;
        _editor = editor;
        _sensitive = plan.Inputs.Where(input => input.Sensitive).Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
        var setup = Phase("准备", plan.Setup);
        _main = Phase("测试步骤", plan.Main, main: true);
        var cleanup = Phase("清理", plan.Cleanup);
        _hasTargets = _entries.Any(row => row.Step?.Arguments.ContainsKey("locator") == true);
        Entry[] phases = [setup, _main, cleanup];
        _tree.ColumnDefinitions = StepColumns(310);
        _tree.Observe(Control.BoundsProperty, e =>
        {
            if (e.NewValue.Width != e.OldValue.Width)
                _tree.ColumnDefinitions = StepColumns(e.NewValue.Width);
        });
        _tree.Connect(phases, row => row.Key, row => row.Children, Row);
        foreach (var phase in phases) _tree.SetExpanded(phase.Key, true);
        _tree.SelectedKey = (_main.Children.FirstOrDefault() ?? setup.Children.FirstOrDefault() ??
            cleanup.Children.FirstOrDefault() ?? _main).Key;
        _tree.SelectionChanged += (_, _) => ShowSelected();
        if (editor != null) editor.StepChanged += RevealEdit;
    }

    private Entry Phase(string name, TestStepDefinition root, bool main = false)
    {
        Entry Add(TestStepDefinition? step, string title, int index = -1)
        {
            var entry = new Entry(_entries.Count + 1, title, step, step == null ? 0 : ++_count, index);
            _entries.Add(entry);
            return entry;
        }

        Entry Step(TestStepDefinition step, int index = -1)
        {
            var entry = Add(step, step.Title ?? step.Id, index);
            foreach (var child in step.Children) entry.Children.Add(Step(child));
            return entry;
        }

        var phase = Add(null, name);
        if (root.Kind == TestNodeKind.Sequence)
        {
            for (int i = 0; i < root.Children.Count; i++)
                phase.Children.Add(Step(root.Children[i], main ? i : -1));
        }
        else phase.Children.Add(Step(root));
        return phase;
    }

    private StudioToolWindow Build()
    {
        string identity = _plan.Id + "   v" + _plan.Version;
        var caption = SingleLine(identity, 14, Muted);
        caption.Name = "PlanIdentity";
        caption.HorizontalAlignment = _editor == null ? Alignment.Start : Alignment.End;
        if (_editor != null) _editor.DirtyChanged += dirty =>
        {
            caption.Text = caption.ToolTipText = dirty ? "● 未保存    " + identity : identity;
            caption.Foreground = dirty ? Color.FromRgb(0x914909) : Muted;
        };
        var toolbar = new Border
        {
            Name = "PlanToolbar", Padding = new(10, 5), BackgroundColor = StudioUi.Canvas,
            Child = _editor == null ? caption : Columns("auto,*", _editor.Commands, caption)
        };
        var title = Text("目标控件", 15, Ink);
        if (_editor != null)
            _target.Add(Columns("*,auto", title, _editor.TargetCommands), _locator, _editor.Choices);
        else _target.Add(title, _locator);
        var details = Stack(0, _heading, Rule(), _target, _properties);
        if (_plan.Configuration.Count > 0)
        {
            _inputs.Add(SectionTitle("用例参数"));
            foreach (var (name, value) in _plan.Configuration)
                _inputs.Add(FieldRow(name, _sensitive.Contains(name) ? "••••" : FormatValue(value)));
            details.Add(_inputs);
        }
        _inspector.Content = details;
        ShowSelected();

        var split = Columns("310,1,*", _tree, new Border { BackgroundColor = Edge }, _inspector);
        split.ColumnSpacing = 0;
        var body = new Border { BackgroundColor = Paper, Child = split, Padding = new(0) };
        if (_editor != null)
        {
            Grid.SetRow(_editor.Preview, 2);
            _editor.Preview.Observe(Control.VisibleProperty, e => body.Visible = !e.NewValue);
        }
        var status = _editor?.Status ?? new TextBlock { Text = "只读预览。选择步骤可查看目标控件和参数。", Wrap = false };
        status.FontSize = 13;
        status.Foreground = Paper;
        status.VerticalAlignment = Alignment.Center;
        status.ToolTipText = status.Text;
        status.Observe(TextBlock.TextProperty, e => status.ToolTipText = e.NewValue);
        var footer = new Border
        {
            Name = "PlanStatus", BackgroundColor = Accent, Padding = new(12, 0),
            Child = Columns("*,auto", status, Text("仅仿真", 13, Paper, false))
        };
        var root = new Grid { RowSpec = "auto,1,*,28" };
        var rule = Rule();
        Grid.SetRow(rule, 1);
        Grid.SetRow(body, 2);
        Grid.SetRow(footer, 3);
        root.Add(toolbar, rule, body, footer);
        if (_editor != null) root.Add(_editor.Preview);
        root.Observe(Control.BoundsProperty, e =>
        {
            var size = e.NewValue;
            split.ColumnSpec = size.Width switch
            {
                < 960 => "310,1,*",
                < 1200 => "*,1,470",
                < 1500 => "*,1,520",
                _ => "*,1,620"
            };
            _tree.ItemHeight = size.Height < 520 ? 28 : size.Height < 650 ? 34 : 40;
            int space = size.Height < 520 ? 0 : size.Height < 700 ? 5 : 8;
            _inputs.Spacing = space;
            _inputs.Margin = new(0, space, 0, 0);
            if (_properties.Child is Panel fields) fields.Spacing = space;
            _heading.Padding = new(14, 7 + space);
            _target.Padding = new(14, 8 + space);
            _target.Spacing = 6 + space;
        });
        return ToolWindow("sequence", "测试计划  /  " + (_plan.Title ?? _plan.Id), root,
            _editor == null ? "只读" : "可编辑目标控件");
    }

    private static TextBlock SingleLine(string text, float size, Color ink)
    {
        var line = Text(text, size, ink, false);
        line.ScrollOnOverflow = true;
        line.ToolTipText = text;
        return line;
    }

    private DataGridColumn[] StepColumns(float width)
    {
        var title = $"测试序列  ({_count} 步)";
        if (width < 480) return [new("step", title, Math.Max(24, width))];
        if (!_hasTargets)
            return [new("step", title, width * .55f), new("type", "步骤类型", width * .45f)];
        if (width < 670)
            return [new("step", title, width * .56f), new("target", "目标控件", width * .44f)];
        if (width < 940)
            return [new("step", title, width * .39f), new("target", "目标控件", width * .30f),
                new("value", "输入 / 期望", width * .31f)];
        return [new("step", title, width * .30f), new("target", "目标控件", width * .23f),
            new("value", "输入 / 期望", width * .25f), new("type", "步骤类型", width * .22f)];
    }

    private DataGridRow Row(Entry entry)
    {
        var row = new DataGridRow { AccessibleName = entry.Title };
        if (entry.Step is not { } step)
        {
            row.Add(Bar(10, Text(entry.Title, 14, Accent, false), Text(entry.Children.Count.ToString(), 13, Muted, false)));
            return row;
        }

        var title = SingleLine(entry.Title, 14, step.Enabled ? Ink : Muted);
        var number = Text(entry.Number.ToString("00"), 13, Muted, false);
        row.Name = "PlanStep_" + step.Id;
        row.Add(Columns("auto,18,*", number, DesktopIcons.Create(Icon(step), 18), title));
        if (_hasTargets)
        {
            row.Add(SingleLine(LocatorText(step), 14, Body));
            row.Add(SingleLine(Summary(step), 14, Body));
        }
        row.Add(SingleLine(step.TypeId ?? step.Kind.ToString(), 13, Muted));
        return row;
    }

    private string Summary(TestStepDefinition step)
    {
        if (step.TypeId == "gui.text.secret") return "••••";
        var value = step.Arguments.GetValueOrDefault("text") ?? step.Arguments.GetValueOrDefault("expected");
        if (value == null) return "";
        if (value is { Source: TestBindingSource.Input, Name: { } name } && _plan.Configuration.TryGetValue(name, out var input))
            return _sensitive.Contains(name) ? "••••" : FormatValue(input);
        return FormatBinding(value);
    }

    private void RevealEdit(int index)
    {
        // Replace the immutable row by stable key, including when it is off screen.
        var entry = _main.Children[index] with { Step = _editor!.Step(index) };
        _entries[entry.Key - 1] = entry;
        _main.Children[index] = entry;
        _tree.SetExpanded(_main.Key, true);
        if (_tree.SelectedKey == entry.Key) ShowSelected();
        else _tree.SelectedKey = entry.Key;
        _tree.ScrollIntoView(_tree.SelectedIndex);
    }

    private void ShowSelected()
    {
        if (!_tree.HasSelection) return;
        var entry = _entries[_tree.SelectedKey - 1];
        _editor?.Select(entry.MainIndex);
        _inspector.ScrollToTop();

        var heading = Text(entry.Title, 18, Ink);
        heading.Name = "PlanStepTitle";
        if (entry.Step is not { } step)
        {
            _heading.Child = Columns("26,*", DesktopIcons.Create("sequence", 22), heading);
            _target.Visible = false;
            _properties.Child = FieldRow("直接子步骤", entry.Children.Count.ToString());
            return;
        }

        string description = (step.TypeId ?? step.Kind.ToString()) + "   /   " + step.Id;
        if (!step.Enabled) description += "   （已禁用）";
        _heading.Child = Columns("30,*", DesktopIcons.Create(Icon(step), 26), Stack(2, heading, Text(description, 13, Muted)));
        _target.Visible = step.Arguments.TryGetValue("locator", out var locator);
        if (locator != null)
        {
            var selector = Text(LocatorText(step), 15, Ink);
            selector.Name = "PlanLocator";
            var end = locator.Value?.Items.LastOrDefault();
            var type = end?.Fields.GetValueOrDefault("type")?.Text;
            var by = end?.Fields.GetValueOrDefault("by")?.Text;
            _locator.Child = type == null ? selector :
                Columns("*,0.85*", selector, Text(type + "   /   " + by, 13, Muted));
        }
        else _locator.Child = null;

        var fields = Stack(_inputs.Spacing, SectionTitle("步骤参数"));
        foreach (var (key, value) in step.Arguments)
        {
            if (key == "locator") continue;
            var label = key switch
            {
                "expected" => step.TypeId == "gui.assert.text" ? "期望文本" : "期望值",
                "text" => "输入文本", "observeMs" => "最长等待", _ => key
            };
            var display = key == "text" && step.TypeId == "gui.text.secret" ? "••••" : FormatBinding(value);
            if (key == "observeMs" && value.Value is { Kind: TestValueKind.Number, Unit: null }) display += " ms";
            fields.Add(FieldRow(label, display));
        }
        if (step.StopOnFail) fields.Add(FieldRow("判定失败时", "停止后续测试"));
        if (fields.Children.Count == 1)
            fields.Add(FieldRow("步骤超时", step.Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " s"));
        _properties.Child = fields;
    }

    private static Border SectionTitle(string title) => new()
    {
        Child = Text(title, 14, Ink, false), BackgroundColor = StudioUi.Canvas, Padding = new(14, 5)
    };

    private static Grid FieldRow(string label, string value)
    {
        var row = Columns("148,*", Text(label, 14, Muted), Text(value, 14, Ink));
        row.Padding = new(14, 4);
        return row;
    }

    private static string Icon(TestStepDefinition step) => step.TypeId switch
    {
        "gui.session.attach" => "remote",
        "gui.assert.text" => "gui-assert",
        "gui.control.focus" => "gui-find",
        "gui.text.commit" or "gui.text.secret" => "gui-enter",
        "gui.control.click" => "gui-click",
        "gui.capture" => "gui-capture",
        "gui.input.cancel" => "stop",
        _ => step.Children.Count > 0 ? "sequence" : "step"
    };

    private static string LocatorText(TestStepDefinition step) =>
        step.Arguments.TryGetValue("locator", out var binding) ? FormatBinding(binding) : "";

    private static string FormatBinding(TestBinding binding) => binding.Source switch
    {
        TestBindingSource.Literal when binding.Value is { } value => FormatValue(value),
        TestBindingSource.Input => "用例参数 / " + binding.Name,
        TestBindingSource.Output => $"{binding.Source}.{binding.Step}.{binding.Name}",
        _ => $"{binding.Source}.{binding.Name}"
    };

    private static string FormatValue(TestValue value) => value.Kind switch
    {
        TestValueKind.Text => value.Text ?? "",
        TestValueKind.Number => value.Number.ToString(CultureInfo.InvariantCulture) + (value.Unit == null ? "" : " " + value.Unit),
        TestValueKind.Boolean => value.Boolean ? "true" : "false",
        TestValueKind.Array when value.Items.Count != 0 && value.Items.All(item => item.Fields.ContainsKey("selector")) =>
            string.Join(" / ", value.Items.Select(item => item.Fields["selector"].Text)),
        _ => value.Kind.ToString()
    };
}
