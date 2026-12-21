using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using InputKey = SimpleSharp.Gui.Key;

namespace Ate;

public sealed partial class VisualDesk
{
    private static int SubtreeEnd(IReadOnlyList<Block> nodes, int start)
    {
        var ids = new HashSet<string> { nodes[start].Id };
        int i = start + 1;
        while (i < nodes.Count && ids.Contains(nodes[i].Parent)) ids.Add(nodes[i++].Id);
        return i;
    }

    private void Add(BlockKind kind)
    {
        var next = NewBlock(kind);
        if (Project.Blocks.FirstOrDefault(b => b.Id == Selected) is { HasOutput: true, Wave: false } source &&
            (ScalarMath.Binary(kind) || next.Condition || kind is BlockKind.Absolute or BlockKind.Report ||
                kind == BlockKind.Check && source.Kind is BlockKind.Device or BlockKind.Panel))
            next = next with { Input = source.Id, Unit = source.Unit };
        Add(next);
    }

    private void Add(Block block)
    {
        var current = Project.Blocks.FirstOrDefault(b => b.Id == Selected);
        if (current == null) Edit(Project with { Blocks = [..Project.Blocks, block] }, block.Id);
        else
        {
            if (current.Container) _collapsed.Remove(current.Id);
            MoveStep(block.Id, current.Id, current.Container, addition: block);
        }
    }

    private void Shift(int delta)
    {
        var current = Project.Blocks.FirstOrDefault(b => b.Id == Selected);
        if (current == null) return;
        var siblings = Project.Blocks.Where(b => b.Parent == current.Parent).ToArray();
        int target = Array.IndexOf(siblings, current) + delta;
        if (target >= 0 && target < siblings.Length)
            MoveStep(Selected, siblings[target].Id, false, delta < 0);
    }

    private Block[] _copied = [];

    private Block[] SelectedForest()
    {
        var keys = Shell.Find<ScrollViewer>("Board").Content is TreeDataGrid<string> tree
            ? tree.SelectedKeys.ToHashSet() : new HashSet<string> { Selected };
        var selected = new List<Block>();
        foreach (var b in Project.Blocks)
        {
            if (!keys.Contains(b.Id) && !keys.Contains(b.Parent)) continue;
            keys.Add(b.Id);
            selected.Add(b);
        }
        return [..selected];
    }

    private void CopySteps()
    {
        _copied = SelectedForest();
        Status = $"已复制 {_copied.Length} 个步骤，粘贴到当前步骤之后";
    }

    private void PasteSteps()
    {
        if (_copied.Length == 0) { Status = "请先复制步骤"; return; }
        if (Project.Blocks.Length + _copied.Length > 512) throw new InvalidDataException("粘贴后超过 512 个步骤");
        var nodes = Project.Blocks.ToList();
        int anchor = nodes.FindIndex(b => b.Id == Selected);
        int insert = anchor < 0 ? nodes.Count : SubtreeEnd(nodes, anchor);
        string parent = anchor < 0 ? "" : nodes[anchor].Parent;
        var used = nodes.Select(b => b.Id).ToHashSet();
        var names = new Dictionary<string, string>();
        int next = 1;
        foreach (var b in _copied)
        {
            while (!used.Add("n" + next)) next++;
            names[b.Id] = "n" + next++;
        }
        var copies = _copied.Select(b => b with
        {
            Id = names[b.Id], Parent = names.GetValueOrDefault(b.Parent, parent),
            Input = names.GetValueOrDefault(b.Input, b.Input), X = 0, Y = 0, DataPosition = null,
            Component = b.Component is not { } call ? null : call with
                { Inputs = call.Inputs.Select(i => i with { Source=names.GetValueOrDefault(i.Source,i.Source) }).ToArray() },
            InputB = b.InputB is { } second ? names.GetValueOrDefault(second, second) : null
        }).ToArray();
        nodes.InsertRange(insert, copies);
        Edit(Project with { Blocks = [..nodes] }, copies[0].Id);
    }

    private void ToggleDisabled()
    {
        var current = Project.Blocks.FirstOrDefault(x => x.Id == Selected);
        if (current != null) ReplaceBlock(current with { Disabled = !current.Disabled });
    }

    private void DeleteSelected()
    {
        var removed = SelectedForest().Select(x => x.Id).ToHashSet();
        if (removed.Count == 0) return;
        var nodes = Project.Blocks.ToList();
        int start = nodes.FindIndex(b => removed.Contains(b.Id));
        nodes.RemoveAll(b => removed.Contains(b.Id));
        if (nodes.FirstOrDefault(n => removed.Contains(n.Input) || n.InputB != null && removed.Contains(n.InputB) ||
            n.Component?.Inputs.Any(i => removed.Contains(i.Source)) == true) is { } user)
            throw new InvalidDataException($"“{user.Title}”仍使用该步骤的输出，请先更改输入");
        Edit(Project with { Blocks = [..nodes] }, nodes.Count == 0 ? "" : nodes[Math.Min(start, nodes.Count - 1)].Id);
        _collapsed.ExceptWith(removed);
        Status = $"已删除 {removed.Count} 个步骤，可撤销";
    }

    private void SequenceCommands(TreeDataGrid<string> tree)
    {
        void Rename()
        {
            if (tree.SelectedIndex >= 0 && tree.GetRealizedItem(tree.SelectedIndex) is ContainerControl item &&
                item.Children[0] is StepRow row) row.Rename();
        }
        tree.SelectionMode = SelectionMode.Multiple;
        tree.ContextMenu = new([
            new MenuAction("重命名    F2", () => Guard(Rename)),
            new MenuAction("切换断点    F9", () => ToggleBreakpoint(Selected)),
            new MenuAction("编辑断点条件    Ctrl+F9", OpenBreakpointEditor),
            new MenuSeparator(),
            new MenuAction("提取为组合节点", () => Guard(ExtractSelected)),
            new MenuAction("复制所选及子步骤    Ctrl+C", () => Guard(CopySteps)),
            new MenuAction("粘贴到同级    Ctrl+V", () => Guard(PasteSteps)),
            new MenuSeparator(),
            new MenuAction("上移一步    Ctrl+↑", () => Guard(() => Shift(-1))),
            new MenuAction("下移一步    Ctrl+↓", () => Guard(() => Shift(1))),
            new MenuSeparator(),
            new MenuAction("启用或禁用当前步骤    Ctrl+D", () => Guard(ToggleDisabled)),
            new MenuAction("删除所选及子步骤    Del", () => Guard(DeleteSelected)),
            new MenuAction("撤销    Ctrl+Z", () => Guard(() => Restore(_undo, _redo)))
        ]);
        tree.KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Handled) return;
            if (e.Key == (int)InputKey.F2)
            {
                e.Handled = true;
                Guard(Rename);
                return;
            }
            Action? command = ((InputKey)e.Key, (KeyModifiers)e.Modifiers) switch
            {
                (InputKey.C, KeyModifiers.Ctrl) => CopySteps,
                (InputKey.V, KeyModifiers.Ctrl) => PasteSteps,
                (InputKey.Up, KeyModifiers.Ctrl) => () => Shift(-1),
                (InputKey.Down, KeyModifiers.Ctrl) => () => Shift(1),
                (InputKey.D, KeyModifiers.Ctrl) => ToggleDisabled,
                (InputKey.Delete, KeyModifiers.None) => DeleteSelected,
                (InputKey.Z, KeyModifiers.Ctrl) => () => Restore(_undo, _redo),
                (InputKey.Y, KeyModifiers.Ctrl) => () => Restore(_redo, _undo),
                _ => null
            };
            if (command == null) return;
            e.Handled = true;
            Guard(command);
            if (Shell.Find<ScrollViewer>("Board").Content is TreeDataGrid<string> next)
                next.Context?.TryFocus(next);
        };
    }

    private void TreeDrop(TreeDataGrid<string> tree, Point point, string? id, PaletteEntry kind, bool commit)
    {
        if (Busy || !tree.WindowBounds.Contains(point)) return;
        for (int i = tree.FirstRealizedIndex; i < tree.FirstRealizedIndex + tree.RealizedCount; i++)
        {
            if (tree.GetRealizedItem(i) is not ContainerControl item || !item.WindowBounds.Contains(point) ||
                item.Children[0] is not StepRow row) continue;
            var target = Project.Blocks.Single(b => b.Id == row.Id);
            DropAt(id, kind, target, item.WindowBounds, point, commit);
            return;
        }
        Status = "请拖到目标行";
    }

    private void EnableToolDrops(Dictionary<Button, PaletteEntry> tools, Control table)
    {
        foreach (var (button, kind) in tools)
        {
            void Drag(Point point, bool commit)
            {
                if (!button.IsPressed || !table.WindowBounds.Contains(point)) return;
                if (table is TreeDataGrid<string> tree) TreeDrop(tree, point, null, kind, commit);
                else if (table is NodeGraph graph && commit) Guard(() => DropOnGraph(graph, kind, point));
                else if (commit) Guard(() => AddTool(kind));
            }
            button.PointerMove += (_, e) => Drag(e.WindowPosition, false);
            button.PointerUp += (_, e) => Drag(e.WindowPosition, true);
        }
    }

    private sealed class StepRow(VisualDesk desk, TreeDataGrid<string> tree, Block node) : DataGridRow
    {
        internal Block Node = node;
        internal string Id => Node.Id;
        internal readonly StepName NameCell = new();
        internal bool SelectForCommand()
        {
            string id = Id;
            if (tree.SelectedKey != id)
            {
                var selection = tree.SelectedKeys;
                if (selection.Contains(id)) tree.SelectKeys(selection.Prepend(id));
                else tree.SelectedKey = id;
            }
            // A pending invalid property edit can veto the selection change.
            return desk.Selected == id;
        }
        internal void RefreshMarker()
        {
            var point = desk._breakpoints.GetValueOrDefault(Id);
            NameCell.Show(Id == desk._currentStep, point, point == null ? "" : desk.Describe(Node, point), desk.EditStops);
        }
        private StepName? _label;
        internal void EndRename()
        {
            if (_label == null) return;
            var editor = Children[0];
            InsertChild(0, _label);
            _label = null;
            RemoveChild(editor);
        }

        internal void Rename()
        {
            if (_label != null || Context == null) return;
            var block = desk.Project.Blocks.Single(b => b.Id == Id);
            var editor = new TextBox { Text = block.Title, Padding = new(4, 1) };
            _label = NameCell;
            InsertChild(0, editor);
            RemoveChild(_label);
            editor.KeyDown += (_, e) =>
            {
                if (!e.IsDown || e.Handled || editor.PreeditText.Length != 0) return;
                if (e.Key == (int)InputKey.Enter)
                {
                    e.Handled = true;
                    string name = editor.Text.Trim();
                    if (name.Length is 0 or > 64) { desk.Status = "步骤名应为 1 至 64 个字符"; return; }
                    EndRename();
                    if (name != block.Title) desk.Guard(() => desk.ReplaceBlock(block with { Title = name }));
                }
                else if (e.Key == (int)InputKey.Escape) { e.Handled = true; EndRename(); }
                else return;
                var board = desk.Shell.Find<ScrollViewer>("Board");
                if (board.Content is TreeDataGrid<string> active) active.Context?.TryFocus(active);
            };
            editor.LostFocus += (_, _) => EndRename();
            if (Context.TryFocus(editor)) editor.Select(0, editor.Text.Length);
            else EndRename();
        }

        private Point? _start;
        private bool _dragging;
        protected override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (!desk.Busy && !NameCell.Point.WindowBounds.Contains(e.WindowPosition) && e.Button == PointerButton.Left && e.Modifiers == 0 && !e.IsTouch && TryCapturePointer())
                _start = e.WindowPosition;
        }
        protected override void OnPointerMove(PointerEventArgs e)
        {
            base.OnPointerMove(e);
            if (_start is not { } start || !_dragging && Math.Abs(e.WindowPosition.Y - start.Y) < 5) return;
            _dragging = true;
            desk.TreeDrop(tree, e.WindowPosition, Id, default, false);
        }
        protected override void OnPointerUp(PointerEventArgs e)
        {
            base.OnPointerUp(e);
            if (_start == null) return;
            bool commit = _dragging;
            _start = null;
            _dragging = false;
            ReleasePointerCapture();
            if (commit) desk.TreeDrop(tree, e.WindowPosition, Id, default, true);
        }
        protected override void OnPointerCaptureLost()
        {
            _start = null;
            _dragging = false;
            base.OnPointerCaptureLost();
        }

        protected override void OnContextMenuRequested(ContextMenuRequestEventArgs e)
        {
            if (e.Trigger == ContextMenuTrigger.Pointer && !SelectForCommand()) { e.Handled = true; return; }
            base.OnContextMenuRequested(e);
        }
    }
}
