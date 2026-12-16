using Ate.Visual;
using SimpleSharp.Gui;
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
        var block = NewBlock(kind);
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

    private void DeleteSelected()
    {
        int start = Array.FindIndex(Project.Blocks, b => b.Id == Selected);
        if (start < 0) return;
        var nodes = Project.Blocks.ToList();
        int end = SubtreeEnd(nodes, start);
        var removed = nodes.GetRange(start, end - start).Select(x => x.Id).ToHashSet();
        nodes.RemoveRange(start, end - start);
        if (nodes.FirstOrDefault(n => removed.Contains(n.Input)) is { } user)
            throw new InvalidDataException($"“{user.Title}”仍使用该步骤的输出，请先更改输入");
        Edit(Project with { Blocks = [..nodes] }, nodes.Count == 0 ? "" : nodes[Math.Min(start, nodes.Count - 1)].Id);
        _breakpoints.ExceptWith(removed);
        _collapsed.ExceptWith(removed);
        Status = $"已删除 {removed.Count} 个步骤，可撤销";
    }

    private void SequenceCommands(TreeDataGrid<string> tree)
    {
        tree.ContextMenu = new([
            new MenuAction("上移一步    Ctrl+↑", () => Guard(() => Shift(-1))),
            new MenuAction("下移一步    Ctrl+↓", () => Guard(() => Shift(1))),
            new MenuSeparator(),
            new MenuAction("删除所选及子步骤    Del", () => Guard(DeleteSelected)),
            new MenuAction("撤销    Ctrl+Z", () => Guard(() => Restore(_undo, _redo)))
        ]);
        tree.KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Handled) return;
            Action? command = ((InputKey)e.Key, (KeyModifiers)e.Modifiers) switch
            {
                (InputKey.Up, KeyModifiers.Ctrl) => () => Shift(-1),
                (InputKey.Down, KeyModifiers.Ctrl) => () => Shift(1),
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

    private sealed class StepRow(TreeDataGrid<string> tree) : DataGridRow
    {
        internal string Id = "";
        protected override void OnContextMenuRequested(ContextMenuRequestEventArgs e)
        {
            if (e.Trigger == ContextMenuTrigger.Pointer && !tree.SelectedKeys.Contains(Id)) tree.SelectedKey = Id;
            base.OnContextMenuRequested(e);
        }
    }
}
