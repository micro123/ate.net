using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private Func<Block>? _draft;

    private void UpdateHeader()
    {
        var state = _draft != null ? "属性待应用" : Dirty ? "已修改" : "";
        string mode = Project.HasPanel ? "本机联合仿真" : !Project.HasInspectionPlan ? "仅仿真" : Project.Inspections == null && Page == "检测方案" && _pcsPage == "设备采集" ? "只读采集" : "记录复算";
        if (_pendingTarget) mode = "目标待应用";
        else if (InstrumentTarget != null || OperationLabel == "复算") mode = OperationLabel;
        if (RemoteSelected) mode = _targets!.Stale ? "数据已过期" : "远程仿真";
        var title = Shell.Find<TextBlock>("HeaderProject");
        title.Text = title.ToolTipText = BlankProject && Name.Text==Project.Name ? "空白工程" :
            $"{Name.Text} / {Project.Model}" + (RemoteSelected ? "   ·   " + _targets!.NameOfTarget : "");
        var status=Shell.Find<TextBlock>("Header");
        status.Text=status.ToolTipText=state.Length == 0 ? mode : $"{mode}    ·    {state}";
        UpdateCloseCommand();
        Shell.Find<Button>("Undo").IsEnabled = Shell.Find<MenuItem>("UndoMenu").IsEnabled =
            !Busy && !Shell.Find<Border>("RemotePage").Visible && (_draft != null || _undo.Count > 0);
    }

    private Block ReadDraft()
    {
        Block next;
        try { next = _draft!(); }
        catch (FormatException) { throw new InvalidDataException("数值格式无效，请修正或放弃本次输入"); }
        VisualRun.CheckParameters(Project.Resolve(next));
        PanelActions.Shape(next);
        if (next.Action != null)
        {
            var role = Project.DeviceRoles!.Single(r => r.Id == next.Device);
            role.Driver.Domain.Resolve(next.Action).CheckValue(next.Value);
            if (role.Driver.Domain.ReaderVersion >= 6 && !Project.DisabledSteps().Contains(next.Id))
            {
                var action = role.Driver.Domain.Capabilities(role.Link)?.Require(next.Action.Method);
                if (next.Input == "" && action?.Minimum != null) action.Check(next.Value);
            }
        }
        return next;
    }

    private void CommitDraft(string? selection = null)
    {
        if (_draft == null) return;
        var next = ReadDraft();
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
