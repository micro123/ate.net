using Ate.Controls;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

internal sealed class RecipeTable : IDisposable
{
    private readonly ConsoleViewModel _model;
    private readonly TreeDataGrid<int> _grid;
    private RecipeOutline _outline = new(Scripts.LabPlan.Blank);
    private IDisposable? _binding;
    private bool _changing;
    private int _executing;

    public RecipeTable(ConsoleViewModel model, TreeDataGrid<int> grid)
    {
        _model = model;
        _grid = grid;
        model.RecipeChanged += Bind;
        model.RecipeExecuting += Highlight;
        grid.SelectionChanged += Select;
        grid.KeyDown += KeyDown;
        grid.ContextMenu = new([
            new MenuAction("上移", () => model.ShiftRecipe(-1)),
            new MenuAction("下移", () => model.ShiftRecipe(1)),
            new MenuSeparator(),
            new MenuAction("启用所选", () => model.ModifyRecipe("enable")),
            new MenuAction("禁用所选", () => model.ModifyRecipe("disable")),
            new MenuAction("删除所选", () => model.ModifyRecipe("remove")),
            new MenuSeparator(),
            new MenuAction("撤销序列更改", model.UndoRecipeEdit)
        ]);
    }

    private void Bind(RecipeOutline outline, int key)
    {
        _changing = true;
        try
        {
            _outline = outline;
            _executing = 0;
            _binding?.Dispose();
            _binding = _grid.Connect(outline.Roots, node => node.Key, node => node.Children,
                node => new RecipeRow(this, node), (row, node) => ((RecipeRow)row).Display(node));
            foreach (var group in outline.Nodes.Values.Where(n => n.Group))
                _grid.SetExpanded(group.Key, true);
            if (outline.Nodes.ContainsKey(key))
            {
                _grid.SelectedKey = key;
                _grid.ScrollIntoView(_grid.SelectedIndex);
            }
            else _grid.ClearSelection();
        }
        finally { _changing = false; }
    }

    private void Select(object? sender, EventArgs e)
    {
        if (!_changing) _model.PickRecipe(_grid.SelectedKeys.Where(_outline.Nodes.ContainsKey).ToArray());
    }

    private void KeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.IsDown || _model.Busy) return;
        if (e.Key == (int)Key.Delete) _model.ModifyRecipe("remove");
        else if (e.Key == (int)Key.Z && e.Modifiers == (uint)KeyModifiers.Ctrl) _model.UndoRecipeEdit();
        else return;
        e.Handled = true;
    }

    private IEnumerable<RecipeNode> Visible(List<RecipeNode> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
            if (row.Group && _grid.IsExpanded(row.Key))
                foreach (var child in Visible(row.Children)) yield return child;
        }
    }

    private void Highlight(int number)
    {
        _executing = number;
        if (number > 0)
        {
            foreach (var group in _outline.Nodes.Values.Where(n => n.Group && n.Start < number && n.End >= number))
                _grid.SetExpanded(group.Key, true);
            int index = Visible(_outline.Roots).TakeWhile(row => row.Key != number).Count();
            if (index < _grid.ItemCount) _grid.ScrollIntoView(index);
        }
        for (int i = _grid.FirstRealizedIndex; i < _grid.FirstRealizedIndex + _grid.RealizedCount; ++i)
            if (_grid.GetRealizedItem(i) is ContainerControl item && item.Children[0] is RecipeRow row) row.Mark();
    }

    private void Drag(RecipeNode source, Point point, bool commit)
    {
        if (!_grid.WindowBounds.Contains(point)) return;
        int index = 0;
        foreach (var row in Visible(_outline.Roots))
        {
            var item = _grid.GetRealizedItem(index++);
            if (item == null || !item.WindowBounds.Contains(point)) continue;
            var rect = item.WindowBounds;
            float y = (point.Y - rect.Y) / rect.Height;
            var placement = row.Group && y is > 0.24f and < 0.76f ? Placement.Into :
                y < 0.5f ? Placement.Before : Placement.After;
            if (commit) _model.MoveRecipe(source.Key, row.Key, placement);
            else
            {
                var where = placement switch { Placement.Before => "之前", Placement.After => "之后", _ => "组内" };
                _model.ScriptStatus = $"移动 {source.Title}  →  {row.Title} {where}";
            }
            return;
        }
    }

    private sealed class RecipeRow : DataGridRow
    {
        private readonly RecipeTable _table;
        private readonly TextBlock _label = StudioUi.Text("",14,StudioUi.Ink,false);
        private readonly Border _marker = new() {VerticalAlignment=Alignment.Center};
        private readonly TextBlock _ordinal = StudioUi.Text("",13,StudioUi.Paper,false);
        private readonly Image _folder = DesktopIcons.Create("files",17);
        private readonly Image _current = DesktopIcons.Create("play",17);
        private RecipeNode _node;
        private Point? _start;
        private bool _dragging;

        internal RecipeRow(RecipeTable table, RecipeNode node)
        {
            _table = table;
            _node = node;
            _ordinal.HorizontalAlignment = Alignment.Center;
            _marker.CornerRadius = 5;
            _marker.Height = 24;
            _label.ScrollOnOverflow = true;
            var title = StudioUi.Columns("30,*",_marker,_label);
            title.IsHitTestVisible=false;
            Add(title);
            for (int i = 1; i < 7; i++) Add(new TextBlock { Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center });
            Display(node);
        }

        private void Cell(int index, string text) => ((TextBlock)Children[index]).Text = text;
        internal void Mark()
        {
            if (_node.Group)
            {
                _marker.Child = _folder;
                _marker.BackgroundColor = Color.Transparent;
                _label.Foreground = StudioUi.Accent;
                _label.Text = _node.Title;
                AccessibleName = $"分组 {_node.Title}，{_node.End-_node.Start} 步";
                return;
            }
            var step = _table._outline.Plan.Sequence[_node.Start];
            bool current = _table._executing == _node.Key;
            _ordinal.Text = _node.Key.ToString("00");
            _marker.BackgroundColor = current ? StudioUi.Mint : step.Enabled ? StudioUi.Accent : StudioUi.Muted;
            _marker.Child = current ? _current : _ordinal;
            _label.Text = step.Item;
            _label.Foreground = current ? StudioUi.Good : step.Enabled ? StudioUi.Ink : StudioUi.Muted;
            AccessibleName = $"步骤 {_node.Key}，{step.Item}，{(current ? "执行中" : step.Enabled ? "启用" : "禁用")}";
        }

        internal void Display(RecipeNode node)
        {
            _node = node;
            Mark();
            ((TextBlock)Children[1]).Foreground = StudioUi.Muted;
            if (node.Group)
            {
                Cell(1, $"{node.End - node.Start} 步");
                for (int i = 2; i < 7; i++) Cell(i, "");
                return;
            }
            var step = _table._outline.Plan.Sequence[node.Start];
            var item = _table._outline.Plan.Library.Single(i => i.Name == step.Item);
            static string Field(string? expression, double value) => string.IsNullOrEmpty(expression) ? $"{value:G}" : "=" + expression;
            Cell(1, !step.Enabled ? "禁用" : string.IsNullOrEmpty(step.Bindings?.Enabled) ? "启用" : "按条件");
            if (step.Enabled) ((TextBlock)Children[1]).Foreground = StudioUi.Good;
            Cell(2, Field(step.Bindings?.Argument, step.Argument));
            Cell(3, Field(step.Bindings?.Low, step.Low));
            Cell(4, Field(step.Bindings?.High, step.High));
            Cell(5, item.Unit);
            Cell(6, item.Role + "." + item.Command);
        }

        protected override void OnContextMenuRequested(ContextMenuRequestEventArgs e)
        {
            if (e.Trigger == ContextMenuTrigger.Pointer && !_table._grid.SelectedKeys.Contains(_node.Key))
                _table._grid.SelectedKey = _node.Key;
            base.OnContextMenuRequested(e);
        }

        protected override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (_table._model.Busy || e.Button != PointerButton.Left || e.Modifiers != 0 || e.IsTouch) return;
            if (TryCapturePointer()) _start = e.WindowPosition;
        }

        protected override void OnPointerMove(PointerEventArgs e)
        {
            base.OnPointerMove(e);
            if (_start is not { } start) return;
            if (!_dragging && Math.Abs(e.WindowPosition.Y - start.Y) < 5) return;
            _dragging = true;
            _table.Drag(_node, e.WindowPosition, false);
        }

        protected override void OnPointerUp(PointerEventArgs e)
        {
            base.OnPointerUp(e);
            if (_start == null) return;
            bool drop = _dragging;
            ReleasePointerCapture();
            _dragging = false;
            _start = null;
            if (drop) _table.Drag(_node, e.WindowPosition, true);
        }

        protected override void OnPointerCaptureLost()
        {
            _start = null;
            _dragging = false;
            base.OnPointerCaptureLost();
        }
    }

    public void Dispose()
    {
        _model.RecipeChanged -= Bind;
        _model.RecipeExecuting -= Highlight;
        _grid.SelectionChanged -= Select;
        _grid.KeyDown -= KeyDown;
        _grid.ContextMenu = null;
        _binding?.Dispose();
    }
}
