using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed record VariableRow(int Id, string Name, string Type, string Scope, string Expression, string Value);
public sealed record BindingRow(int Id, string Title, string Group, string Summary, StepBindings Bindings);

public sealed partial class ConsoleViewModel
{
    [Observable] private int _variableId;
    [Observable] private string _variableName = "scale";
    [Observable] private string _variableType = "number";
    [Observable] private string _variableScope = "project";
    [Observable] private string _variableExpression = "1";
    [Observable] private string _variableInfo = "";
    [Observable] private int _bindingId;
    [Observable] private string _bindArgument = "";
    [Observable] private string _bindLow = "";
    [Observable] private string _bindHigh = "";
    [Observable] private string _bindEnabled = "";
    [Observable] private string _bindingTitle = "请选择步骤";
    public VariableRow[] VariableRows { get; private set; } = [];
    public bool HasVariables => VariableRows.Length>0;
    public BindingRow[] BindingRows { get; private set; } = [];
    private (string? Lab, string Station, string Serial)? _variableSource;

    [Command] private void ShowVariables() => DockRequested?.Invoke("@variables");
    [Command] private void NextType() => VariableType = VariableType switch
    {
        "number" => "boolean", "boolean" => "text", _ => "number"
    };

    private VariableFrame Frame(LabPlan lab)
    {
        var target = _stations[_scriptStation];
        return new(lab, target.Id, target.Serial);
    }

    private void SelectVariable()
    {
        if (VariableRows.FirstOrDefault(r => r.Id == VariableId) is not { } row) return;
        VariableName = row.Name;
        VariableScope = row.Scope;
        VariableType = row.Type;
        VariableExpression = row.Expression;
    }

    private void SelectBinding()
    {
        var row = BindingRows.FirstOrDefault(r => r.Id == BindingId);
        var b = row?.Bindings ?? new();
        BindingTitle = row == null ? "请选择步骤" : row.Group + " / " + row.Title;
        BindArgument = b.Argument;
        BindLow = b.Low;
        BindHigh = b.High;
        BindEnabled = b.Enabled;
    }

    private void RefreshVariables()
    {
        var target = _stations[_scriptStation];
        var key = (_scripts?.Lab, target.Id, target.Serial);
        if (_variableSource == key) return;
        _variableSource = key;
        try
        {
            var lab = CurrentLab();
            var frame = Frame(lab);
            VariableRows = (lab.Variables ?? []).Select((d, i) => new VariableRow(i + 1, d.Name,
                d.Type, d.Scope, d.Expression, $"{frame.At(d.Scope)[d.Name]}")).ToArray();
            BindingRows = frame.Resolved.Sequence.Select((s, i) =>
                new BindingRow(i + 1, $"{i + 1:00}  {s.Item}", s.Group,
                    $"{(s.Enabled ? "启用" : "禁用")}   {s.Argument:G}   [{s.Low:G}, {s.High:G}]", s.Bindings ?? new())).ToArray();
            VariableInfo = $"{ScriptTarget}   {target.Serial}   ·   {VariableRows.Length} 个变量，{lab.Sequence.Count(s => s.Bindings != null)} 个步骤已绑定";
        }
        catch (InvalidDataException error)
        {
            VariableInfo = error.Message;
            VariableRows = [];
            BindingRows = [];
        }
        OnPropertyChanged(nameof(VariableRows));
        OnPropertyChanged(nameof(HasVariables));
        OnPropertyChanged(nameof(BindingRows));
        VariableId = Math.Min(VariableId, VariableRows.Length);
        BindingId = Math.Clamp(BindingId, BindingRows.Length == 0 ? 0 : 1, BindingRows.Length);
        SelectVariable();
        SelectBinding();
    }

    // Designers update the lab document without stealing focus from a docked tool.
    private void ApplyLabDraft(LabPlan lab, string status)
    {
        lab.Validate();
        var next = _scripts! with { Lab = lab.Text() };
        next.CheckSize();
        if (next != _scripts)
        {
            PushUndo();
            _scripts = next;
            if (_scriptIndex == 3)
            {
                _loadingSource = true;
                try { ScriptSource = next.Lab!; }
                finally { _loadingSource = false; }
            }
            UpdateScriptTitle();
        }
        ScriptStatus = status;
    }

    [Command] private void AddVariable() => ChangeVariable("add");
    [Command] private void UpdateVariable() => ChangeVariable("edit");
    [Command] private void RemoveVariable() => ChangeVariable("remove");
    [Command] private void PreviewVariable() => StudioAction(() =>
    {
        var result = Frame(CurrentLab()).Preview(VariableScope.Trim(), VariableExpression, VariableType);
        ScriptStatus = VariableInfo = $"{ScriptTarget}   {VariableType}   =   {result}";
    });

    private void ChangeVariable(string action) => StudioAction(() =>
    {
        var lab = CurrentLab();
        var definitions = (lab.Variables ?? []).ToList();
        var def = new VariableDefinition(VariableName.Trim(), VariableType, VariableScope.Trim(), VariableExpression.Trim());
        int index = VariableId - 1;
        if (action == "add") { index = definitions.Count; definitions.Add(def); }
        else if (index < 0 || index >= definitions.Count) throw new InvalidDataException("请选择一个变量。");
        else if (action == "remove") definitions.RemoveAt(index);
        else definitions[index] = def;
        var draft = lab with { Variables = definitions.Count == 0 ? null : definitions.ToArray() };
        draft.Validate();
        _ = Frame(draft);
        ApplyLabDraft(draft, "已应用变量变更，请保存工程。");
        VariableId = Math.Min(index + 1, definitions.Count);
        SelectVariable();
    });

    [Command] private void ApplyBindings() => StudioAction(() =>
    {
        var lab = CurrentLab();
        if (BindingId < 1 || BindingId > lab.Sequence.Length) throw new InvalidDataException("请选择步骤。");
        var bind = new StepBindings(BindArgument.Trim(), BindLow.Trim(), BindHigh.Trim(), BindEnabled.Trim());
        lab.Sequence[BindingId - 1] = lab.Sequence[BindingId - 1] with { Bindings = bind == new StepBindings() ? null : bind };
        lab.Validate();
        _ = Frame(lab);
        ApplyLabDraft(lab, "已更新表达式绑定，清空表达式可恢复使用步骤原值。");
    });
}
