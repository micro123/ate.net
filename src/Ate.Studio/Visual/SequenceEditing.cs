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
            Input = names.GetValueOrDefault(b.Input, b.Input), X = 0, Y = 0, DataPosition = null
        }).ToArray();
        nodes.InsertRange(insert, copies);
        Edit(Project with { Blocks = [..nodes] }, copies[0].Id);
    }

    private void DeleteSelected()
    {
        var removed = SelectedForest().Select(x => x.Id).ToHashSet();
        if (removed.Count == 0) return;
        var nodes = Project.Blocks.ToList();
        int start = nodes.FindIndex(b => removed.Contains(b.Id));
        nodes.RemoveAll(b => removed.Contains(b.Id));
        if (nodes.FirstOrDefault(n => removed.Contains(n.Input)) is { } user)
            throw new InvalidDataException($"“{user.Title}”仍使用该步骤的输出，请先更改输入");
        Edit(Project with { Blocks = [..nodes] }, nodes.Count == 0 ? "" : nodes[Math.Min(start, nodes.Count - 1)].Id);
        _breakpoints.ExceptWith(removed);
        _collapsed.ExceptWith(removed);
        Status = $"已删除 {removed.Count} 个步骤，可撤销";
    }

    private void SequenceCommands(TreeDataGrid<string> tree)
    {
        tree.SelectionMode = SelectionMode.Multiple;
        tree.ContextMenu = new([
            new MenuAction("复制所选及子步骤    Ctrl+C", () => Guard(CopySteps)),
            new MenuAction("粘贴到同级    Ctrl+V", () => Guard(PasteSteps)),
            new MenuSeparator(),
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
                (InputKey.C, KeyModifiers.Ctrl) => CopySteps,
                (InputKey.V, KeyModifiers.Ctrl) => PasteSteps,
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
