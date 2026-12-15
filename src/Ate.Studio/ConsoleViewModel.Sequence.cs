using System.Globalization;
using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private RecipeOutline _outline = new(LabPlan.Blank);
    private int[] _recipeKeys = [];
    private int _sequenceEdits;
    [Observable] private bool _singleRecipe = true;
    internal event Action<RecipeOutline, int>? RecipeChanged;
    internal event Action<int>? RecipeExecuting;

    internal void PickRecipe(int[] keys)
    {
        if (!SequenceOpen) return;
        _recipeKeys = keys;
        int[] indices = _outline.Steps(keys);
        SingleRecipe = indices.Length <= 1;
        if (indices.Length == 0) { StepTitle = "未选择"; return; }
        _stepIndex = indices[0];
        var lab = _outline.Plan;
        RefreshSequence(lab, false);
        if (indices.Length == 1) return;
        StepTitle = $"批量编辑  ·  {indices.Length} 步（留空保持原值）";
        var first = lab.Sequence[_stepIndex];
        var selected = indices.Select(n => lab.Sequence[n]).ToList();
        if (selected.Exists(s => s.Group != first.Group)) StepGroup = "";
        if (selected.Exists(s => s.Argument != first.Argument)) StepArg = "";
        if (selected.Exists(s => s.Low != first.Low)) StepLow = "";
        if (selected.Exists(s => s.High != first.High)) StepHigh = "";
        LibraryLabel = "保留原测试项";
    }

    internal void MoveRecipe(int source, int target, Placement placement) => StudioAction(() =>
    {
        var (lab, index) = _outline.Move(source, target, placement);
        if (lab.Sequence.SequenceEqual(_outline.Plan.Sequence)) return;
        _stepIndex = index;
        SetLabProject(_scripts! with { Lab = lab.Text() });
        ScriptStatus = $"已移动至第 {index + 1} 步。";
    });

    internal void ShiftRecipe(int direction) => StudioAction(() =>
    {
        if (_recipeKeys.Length != 1) throw new InvalidDataException("请选择一个步骤或一个分组移动。");
        var node = _outline.Nodes[_recipeKeys[0]];
        var neighbor = _outline.Neighbor(node, direction) ?? throw new InvalidDataException("已在分组边界。");
        MoveRecipe(node.Key, neighbor.Key, direction < 0 ? Placement.Before : Placement.After);
    });

    [Command] private void RecipeUp() => ShiftRecipe(-1);
    [Command] private void RecipeDown() => ShiftRecipe(1);
    [Command] private void RecipeEnable() => ModifyRecipe("enable");
    [Command] private void RecipeDisable() => ModifyRecipe("disable");
    [Command] private void RecipeRemove() => ModifyRecipe("remove");
    [Command] private void RecipeApply() => ModifyRecipe("apply");
    [Command] private void RecipeUndo() => UndoRecipeEdit();
    internal void UndoRecipeEdit() => StudioAction(() =>
    {
        if (_sequenceEdits == 0) { ScriptStatus = "本次序列编辑没有可撤销的更改。"; return; }
        _sequenceEdits--;
        UndoChange();
        RefreshSequence(CurrentLab());
    });

    internal void ModifyRecipe(string operation) => StudioAction(() =>
    {
        var plan = _outline.Plan;
        int[] selected = _outline.Steps(_recipeKeys);
        if (selected.Length == 0) throw new InvalidDataException("请选择步骤或分组。");
        if (operation == "apply" && selected.Length == 1)
        {
            UpdateStep();
            return;
        }
        static double Number(string text, double original) => string.IsNullOrWhiteSpace(text) ? original :
            double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        var rows = plan.Sequence.ToList();
        foreach (int index in selected.Reverse())
        {
            var step = rows[index];
            if (operation == "remove") rows.RemoveAt(index);
            else rows[index] = operation switch
            {
                "enable" or "disable" => step with { Enabled = operation == "enable" },
                "apply" => step with
                {
                    Group = string.IsNullOrWhiteSpace(StepGroup) ? step.Group : StepGroup,
                    Argument = Number(StepArg, step.Argument),
                    Low = Number(StepLow, step.Low),
                    High = Number(StepHigh, step.High)
                },
                _ => throw new InvalidOperationException("不支持此操作。")
            };
        }
        var next = plan with { Sequence = rows.ToArray() };
        next.Validate();
        if (plan.Sequence.SequenceEqual(next.Sequence)) { ScriptStatus = "没有更改。"; return; }
        SetLabProject(_scripts! with { Lab = next.Text() });
        ScriptStatus = $"已更新 {selected.Length} 步，可一次撤销。";
    });
}
