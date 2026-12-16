using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private Func<Block>? _draft;

    private void UpdateHeader()
    {
        var state = _draft != null ? "属性待应用" : Dirty ? "已修改" : "仅仿真";
        Shell.Find<TextBlock>("Header").Text = $"{Name.Text}   /   {Project.Model}    ·    {state}";
        Shell.Find<Button>("Undo").IsEnabled = _draft != null || _undo.Count > 0;
    }

    private void CommitDraft(string? selection = null)
    {
        if (_draft == null) return;
        Block next;
        try { next = _draft(); }
        catch (FormatException) { throw new InvalidDataException("数值格式无效，请修正或放弃本次输入"); }
        if (next.Judge && next.Spec == "" && next.Low > next.High)
            throw new InvalidDataException("下限不能高于上限");
        var current = Project.Blocks.Single(b => b.Id == next.Id);
        if (next == current)
        {
            Selected = selection ?? Selected;
            Refresh();
            return;
        }
        Edit(Project with { Blocks = Project.Blocks.Select(b => b.Id == next.Id ? next : b).ToArray() },
            selection ?? next.Id);
    }

    private void SwitchSelection(Block target, Action restore)
    {
        if (_draft == null) { Inspect(target); return; }
        try { CommitDraft(target.Id); }
        catch (InvalidDataException e)
        {
            restore();
            Status = e.Message;
        }
    }
}
