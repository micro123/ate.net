using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Views;

// One inspector per session. A step updates existing cells, never the three
// viewports, their offsets, the user's filter or a pending condition edit.
internal sealed partial class DebugInspector : ContainerControl
{
    private readonly Dictionary<string, Block> _blocks;
    private readonly List<(Button Row, TextBlock Title, TextBlock Id)> _stack = [];
    private readonly Dictionary<string,(Grid Row, CheckBox Watch, TextBlock Value)> _variables = [];
    private readonly TextBlock _empty;
    private readonly Action<string> _visit;
    private bool _canEdit;
    internal readonly TextBlock ProgramValues = new() { Wrap=true,Margin=new(10,6) };

    internal DebugInspector(VisualProject project, IReadOnlySet<string> watches, Action<string> visit,
        Action<string> watch, Action edit)
    {
        InitializeLayout();
        _blocks = project.Blocks.ToDictionary(b => b.Id);
        _visit = visit;
        Depth.Text = "等待暂停";
        if(project.Program!=null) Variables.Add(ProgramValues);
        EditPoint.Click += (_, _) => edit();
        foreach (var b in project.Blocks.Where(b => b.HasOutput && !b.Wave))
        {
            var toggle = new CheckBox { IsChecked = watches.Contains(b.Id), VerticalAlignment = Alignment.Center,
                AccessibleName = "监视 " + b.Id, ToolTipText = "监视变量  " + b.Id, IsEnabled = false };
            toggle.CheckedChanged += (_, _) =>
            {
                if (toggle.IsChecked == watches.Contains(b.Id)) return;
                watch(b.Id);
                if (toggle.IsChecked != watches.Contains(b.Id))
                    Application.Current!.Dispatcher.TryPost(() => toggle.IsChecked = watches.Contains(b.Id));
                Filter();
            };
            var value = Cell("—");
            var label = Cell(b.Id);
            label.ToolTipText = b.Title + "    ·    " + b.Id;
            var row = StudioUi.Columns("20,*,*",toggle,label,value);
            row.Padding = new(10,0);
            row.Height = 29;
            _variables.Add(b.Id,(row,toggle,value));
            Variables.Add(row);
        }
        _empty = Cell("没有标量输出");
        _empty.Margin = new(10,6);
        Variables.Add(_empty);
        WatchesOnly.CheckedChanged += (_, _) => Filter();
        Filter();
        RuleView.KeyDown += (_, e) =>
        {
            if (!e.Handled && e.IsDown && e.Key == (int)Key.Escape) { e.Handled = true; CloseRule(); }
        };
    }

    private static TextBlock Cell(string text) => new()
    {
        Text = text, VerticalAlignment = Alignment.Center, Wrap = false, ScrollOnOverflow = true
    };

    private void Filter()
    {
        int count = 0;
        foreach (var item in _variables.Values)
        {
            item.Row.Visible = !WatchesOnly.IsChecked || item.Watch.IsChecked;
            if (item.Row.Visible) count++;
        }
        _empty.Visible = count == 0;
        _empty.Text = WatchesOnly.IsChecked ? "尚未勾选变量" : "没有标量输出";
    }

    internal void AllowChanges(bool allowed, string selected)
    {
        EditPoint.IsEnabled = allowed && _blocks.ContainsKey(selected);
        if (_canEdit == allowed) return;
        _canEdit = allowed;
        RuleView.IsEnabled = allowed;
        foreach (var item in _variables.Values) item.Watch.IsEnabled = allowed;
    }

    internal void PauseAt(string current, string[] parents)
    {
        Depth.Text = $"{parents.Length + 1} 层";
        for (int i = 0; i <= parents.Length; ++i)
        {
            if (i == _stack.Count)
            {
                var title = Cell("");
                var id = Cell("");
                id.Foreground = StudioUi.Muted;
                var cells = StudioUi.Columns("*,*",title,id);
                cells.Padding = new(10,0);
                var button = StudioUi.Link("", () => _visit(id.Text), cells);
                button.Height = 29;
                button.CornerRadius = 0;
                if (i == 0) { button.NormalColor = StudioUi.Tint; title.Foreground = StudioUi.Accent; }
                Frames.Add(button);
                _stack.Add((button,title,id));
            }
            var frame = _stack[i];
            string key = i == 0 ? current : parents[^i];
            frame.Row.Visible = true;
            frame.Title.Text = _blocks.GetValueOrDefault(key)?.Title ?? key;
            frame.Id.Text = key;
            frame.Row.AccessibleName = frame.Row.ToolTipText = $"{frame.Title.Text}    ·    {key}";
        }
        for (int i = parents.Length+1; i < _stack.Count; i++) _stack[i].Row.Visible = false;
    }

    internal void SetReading(string id, double reading)
    {
        if (_variables.TryGetValue(id, out var item))
            item.Value.Text = $"{reading:G7} {_blocks[id].Unit}".TrimEnd();
    }

    internal void OpenRule(Panel editor)
    {
        RuleView.Content = editor;
        RuleView.VerticalOffset = 0;
        Summary.Visible = false;
        RulePane.Visible = true;
    }

    internal void CloseRule()
    {
        RulePane.Visible = false;
        Summary.Visible = true;
        RuleView.Content = null;
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));
}
