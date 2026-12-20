using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private string? _operatorSource;
    private bool _loadingOperator;
    private int _swapSlot = -1;
    [Observable] private string _consoleCaption = "";
    [Observable] private string _consoleLaunch = "";
    [Observable] private string _consoleOrder = "";
    [Observable] private string _consolePrefix = "";
    [Observable] private string _consoleChecks = "";
    [Observable] private bool _consoleTiles;
    [Observable] private string _consoleLayout = "";
    [Observable] private string _consoleUnique = "";
    [Observable] private string _consoleReview = "";
    [Observable] private string _consoleHint = "";
    public string[] ConsoleStages { get; private set; } = [];
    internal int SelectedSlot => _swapSlot;
    [Observable] private string _previewFirst = "";
    [Observable] private string _previewSecond = "";
    [Observable] private string _previewThird = "";
    [Observable] private string _previewFourth = "";
    private bool _unique, _signOff;

    [Command] private void ShowOperator() => DockRequested?.Invoke("@operator");

    private void ResetOperator()
    {
        if (_scripts == null || _operatorSource == _scripts.Source(3)) return;
        _operatorSource = _scripts.Source(3);
        _loadingOperator = true;
        try
        {
            var plan = CurrentLab().Operator ?? OperatorPlan.Default;
            ConsoleCaption = plan.Caption;
            ConsoleLaunch = plan.StartLabel;
            ConsolePrefix = plan.Prefix;
            ConsoleOrder = plan.Order;
            ConsoleChecks = string.Join("\n", plan.Checks);
            ConsoleTiles = plan.Layout == "tiles";
            _unique = plan.Unique;
            _signOff = plan.Review;
        }
        catch (InvalidDataException e) { ConsoleHint = e.Message; return; }
        finally { _loadingOperator = false; }
        PreviewConsole();
    }

    private OperatorPlan DraftOperator()
    {
        var plan = new OperatorPlan(1, ConsoleCaption.Trim(), ConsoleTiles ? "tiles" : "rows",
            ConsoleOrder.Trim().ToUpperInvariant(), ConsolePrefix.Trim(), _unique,
            [.. ConsoleChecks.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)],
            _signOff, ConsoleLaunch.Trim());
        plan.Validate();
        return plan;
    }

    private void PreviewConsole()
    {
        if (_loadingOperator) return;
        _swapSlot = -1;
        OnPropertyChanged(nameof(SelectedSlot));
        ConsoleLayout = ConsoleTiles ? "双列卡片" : "单列列表";
        ConsoleUnique = _unique ? "跨批排重" : "同批排重";
        ConsoleReview = _signOff ? "结果签收" : "直接换件";
        string Slot(int i) => ConsoleOrder.Length <= i ? "—" : $"工位 {char.ToUpperInvariant(ConsoleOrder[i])}    {ConsolePrefix}{i + 1:000}";
        PreviewFirst = Slot(0);
        PreviewSecond = Slot(1);
        PreviewThird = Slot(2);
        PreviewFourth = Slot(3);
        try
        {
            var plan = DraftOperator();
            ConsoleStages = ["录入编号", .. plan.Checks, plan.StartLabel, ConsoleReview];
            ConsoleHint = "点选两个工位可交换扫码顺序。";
        }
        catch (InvalidDataException e) { ConsoleStages = []; ConsoleHint = e.Message; }
        OnPropertyChanged(nameof(ConsoleStages));
    }

    private void SwapSlot(int slot)
    {
        if (ConsoleOrder.Length != 4) { ConsoleHint = "请先填写四个工位。"; return; }
        if (_swapSlot < 0)
        {
            _swapSlot = slot;
            OnPropertyChanged(nameof(SelectedSlot));
            ConsoleHint = $"已选择第 {slot + 1} 格，点另一格交换。";
            return;
        }
        var order = ConsoleOrder.ToCharArray();
        (order[slot], order[_swapSlot]) = (order[_swapSlot], order[slot]);
        ConsoleOrder = new string(order);
        PreviewConsole();
    }

    [Command] private void SwapFirst() => SwapSlot(0);
    [Command] private void SwapSecond() => SwapSlot(1);
    [Command] private void SwapThird() => SwapSlot(2);
    [Command] private void SwapFourth() => SwapSlot(3);
    [Command] private void ToggleLayout() { ConsoleTiles = !ConsoleTiles; PreviewConsole(); }
    [Command] private void ToggleUnique() { _unique = !_unique; PreviewConsole(); }
    [Command] private void ToggleReview() { _signOff = !_signOff; PreviewConsole(); }
    [Command] private void ApplyOperator() => ChangeOperator(false);
    [Command] private void RestoreOperator() => ChangeOperator(true);

    private void ChangeOperator(bool remove) => StudioAction(() =>
    {
        try
        {
            var next = CurrentLab() with { Operator = remove ? null : DraftOperator() };
            if (remove && next.Routes.Length == 0 && next.Text() == LabPlan.Blank.Text() && _scripts!.DevicePlan() == null)
            {
                if (_scripts.Lab != null)
                {
                    PushUndo();
                    _scripts = _scripts with { Lab = null };
                    EditScript(_scriptIndex);
                    DockRequested?.Invoke("@operator");
                }
                ScriptStatus = "已恢复三文件操作流程。";
            }
            else ApplyLabDraft(next, remove ? "已恢复默认操作流程。" : "操作台已写入工程草稿，请保存并发布。");
            _operatorSource = null;
            ResetOperator();
            ConsoleHint = ScriptStatus;
        }
        catch (InvalidDataException e) { ConsoleHint = ScriptStatus = e.Message; }
    });
}
