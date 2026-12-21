using System.Diagnostics;
using System.Security.Cryptography;
using Ate.Controls;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.TestEngine;
using static Ate.StudioUi;

namespace Ate.Views;

// One set of commands follows the selected step. Only the draft owns edits, never
// a recycled tree row or the plan originally loaded from disk.
internal sealed class MusicGuiDemo
{
    private readonly TestPlanDefinition _plan;
    private readonly TestStepDefinition[] _steps;
    private readonly IMusicGuiPlayer _player;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<string?> _choosePlan;
    private TestBinding?[] _savedTargets;
    private int _revision;
    private bool _confirming;
    private int? _discardRevision;
    private readonly Stack<(int Index, TestStepDefinition Step)> _undo = [];
    private readonly Button _run = ActionKey("RunGuiDemo", "运行 GUI 测试", "play", true);
    private readonly Button _view = ActionKey("ViewGuiResult", "结果截图", "gui-capture");
    private readonly Button _undoButton = ActionKey("UndoGuiPick", "撤销拾取", "undo");
    private readonly Button _save = ActionKey("SaveGuiPlan", "另存计划…", "save");
    private readonly Button _pick = ActionKey("PickGuiTarget", "拾取元素", "gui-pick");
    private readonly Button _tree = ActionKey("BrowseGuiTargets", "控件树", "gui-tree");
    private int _selected = -1;
    private int _selectionVersion;
    private BitmapImage? _result;
    private string? _resultDigest;

    internal bool Busy { get; private set; }
    internal bool Dirty { get; private set; }
    internal ContentDialog? ClosePrompt { get; private set; }
    internal Panel Commands { get; }
    internal Panel TargetCommands { get; }
    internal Border Choices { get; } = new() { Name = "GuiChoices", Visible = false };
    internal Border Preview { get; } = new() { Name = "GuiResultPreview", Visible = false, Padding = new(0), BackgroundColor = StudioUi.Canvas };
    internal TextBlock Status { get; } = new() { Name = "GuiDemoStatus", Wrap = false, ScrollOnOverflow = true };
    internal event Action<int>? StepChanged;
    internal event Action<bool>? DirtyChanged;

    internal MusicGuiDemo(TestPlanDefinition plan, IMusicGuiPlayer player, IUiDispatcher dispatcher, Func<string?> choosePlan)
    {
        _plan = plan;
        _steps = plan.Main.Children.ToArray();
        _savedTargets = Targets().ToArray();
        _choosePlan = choosePlan;
        _player = player;
        _dispatcher = dispatcher;
        Commands = Bar(6, _run, _view,
            new Border { Width = 1, Height = 22, Margin = new(4, 0), BackgroundColor = Edge, VerticalAlignment = Alignment.Center },
            _undoButton, _save);
        TargetCommands = Bar(6, _pick, _tree);
        _pick.Click += (_, _) => StartPick(false);
        _tree.Click += (_, _) => StartPick(true);
        _undoButton.Click += (_, _) => Undo();
        _save.Click += (_, _) => Save();
        _view.Click += (_, _) => ShowResult();
        _run.Click += (_, _) => Run();
        _run.Shortcut = "F5";
        _undoButton.Shortcut = "Ctrl+Z";
        _save.Shortcut = "Ctrl+Shift+S";
        _run.ToolTipText = "运行当前草稿 (F5)";
        _undoButton.ToolTipText = "撤销上一次拾取 (Ctrl+Z)";
        _save.ToolTipText = "另存为新计划 (Ctrl+Shift+S)";
        _view.ToolTipText = "查看本次通过的测试截图";
        _pick.ToolTipText = "在播放器中点击目标控件，按 Esc 取消";
        _tree.ToolTipText = "从播放器中选择可唯一定位的控件";
        Status.Text = "选择步骤后可拾取目标控件。按 F5 运行当前草稿。";
        SetBusy(false);
    }

    private static Button ActionKey(string name, string label, string icon, bool primary = false)
    {
        var button = Tool(name, label, primary);
        button.Height = 32;
        DesktopIcons.Attach(button, icon);
        return button;
    }

    internal TestStepDefinition Step(int index) => _steps[index];
    internal byte[] Snapshot() => TestPlanJson.Save(_plan with { Main = _plan.Main with { Children = _steps } });
    private IEnumerable<TestBinding?> Targets() => _steps.Select(s => s.Arguments.GetValueOrDefault("locator"));

    private void Changed(int index)
    {
        _revision++;
        ClearResult();
        SetBusy(false);
        Dirty = !Targets().SequenceEqual(_savedTargets);
        DirtyChanged?.Invoke(Dirty);
        StepChanged?.Invoke(index);
    }

    internal sealed record Segment(int Relation, string Type, string Selector, bool ByAutomationId);

    internal static TestStepDefinition WithLocator(TestStepDefinition step, Segment[] path)
    {
        if (path.Length is < 1 or > 32 || path[0].Relation == 2 ||
            path.Any(s => s.Relation is < 0 or > 2 || string.IsNullOrEmpty(s.Type) || string.IsNullOrEmpty(s.Selector)))
            throw new InvalidDataException("拾取路径无效。");
        if (step.TypeId == "gui.text.commit" && path[^1].Type != "TextBox" ||
            step.TypeId == "gui.text.secret" && path[^1].Type != "PasswordBox")
            throw new InvalidDataException("输入步骤需要匹配的文本框。");
        return step with { Arguments = new Dictionary<string, TestBinding>(step.Arguments)
            { ["locator"] = new(TestBindingSource.Literal, Locator(path)) } };
    }

    private static TestValue Locator(Segment[] path) =>
        TestValue.List(path.Select(s => TestValue.Record(new Dictionary<string, TestValue>
        {
            ["relation"] = TestValue.String(s.Relation switch { 0 => "descendant", 1 => "child", _ => "floating" }),
            ["type"] = TestValue.String(s.Type),
            ["by"] = TestValue.String(s.ByAutomationId ? "automationId" : "name"),
            ["selector"] = TestValue.String(s.Selector)
        })));

    internal void Select(int index)
    {
        if (_selected != index)
        {
            _selectionVersion++;
            _selected = index;
            if (Choices.Visible)
            {
                ClearChoices();
                Status.Text = "已切换步骤。请重新打开控件树。";
            }
        }
        TargetCommands.Visible = index >= 0 && _steps[index].Arguments.GetValueOrDefault("locator")?.Source == TestBindingSource.Literal;
        if (!TargetCommands.Visible) return;
        _pick.Name = "Pick_" + _steps[index].Id;
        _tree.Name = "Tree_" + _steps[index].Id;
    }

    private void ClearChoices()
    {
        Choices.Visible = false;
        Choices.Child = null;
    }

    private void SetBusy(bool busy)
    {
        Busy = busy;
        _run.IsEnabled = _save.IsEnabled = _pick.IsEnabled = _tree.IsEnabled = !busy;
        _view.IsEnabled = !busy && _result != null;
        _undoButton.IsEnabled = !busy && _undo.Count > 0;
        ClearChoices();
    }

    private void Apply(int index, Segment[] path)
    {
        try
        {
            var original = _steps[index];
            var updated = WithLocator(original, path);
            if (Equals(original.Arguments["locator"], updated.Arguments["locator"]))
            {
                ClearChoices();
                Status.Text = "已确认当前目标控件，定位器未变化。";
                return;
            }
            _undo.Push((index, original));
            _steps[index] = updated;
            Changed(index);
            Status.Text = $"已更新「{original.Title ?? original.Id}」的目标。运行使用当前草稿，另存计划可保留修改。";
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException) { Status.Text = error.Message; }
    }

    private void Undo()
    {
        if (Busy || !_undo.TryPop(out var entry)) return;
        _steps[entry.Index] = entry.Step;
        Changed(entry.Index);
        Status.Text = $"已恢复「{entry.Step.Title ?? entry.Step.Id}」原来的目标控件。";
    }

    private async void StartPick(bool tree)
    {
        if (Busy || !TargetCommands.Visible) return;
        int index = _selected, version = _selectionVersion;
        var step = _steps[index];
        SetBusy(true);
        Status.Text = $"正在为「{step.Title ?? step.Id}」打开演示曲库…";
        try
        {
            var result = await _player.PickAsync(tree, () => _dispatcher.TryPost(() =>
                Status.Text = "在蓝框窗口中点击目标控件，按 Esc 取消。")).ConfigureAwait(false);
            _dispatcher.TryPost(() =>
            {
                SetBusy(false);
                if (version != _selectionVersion) Status.Text = "拾取期间切换了步骤，未修改任何目标。";
                else if (result.Picked != null) Apply(index, result.Picked);
                else if (result.Tree.Count > 0) ShowChoices(index, result.Tree);
                else Status.Text = tree ? "未找到可唯一定位的控件。" : "已取消拾取，原步骤保留。";
            });
        }
        catch (Exception error)
        {
            _dispatcher.TryPost(() => { SetBusy(false); Status.Text = "拾取未完成，原步骤保留。 " + error.Message; });
        }
    }

    private void ShowChoices(int index, List<Segment[]> choices)
    {
        var current = _steps[index].Arguments["locator"].Value;
        int selected = choices.FindIndex(path => Equals(current, Locator(path)));
        var list = new ComboBox
        {
            Name = "GuiTargetList", AccessibleName = "可选目标控件", Height = 32,
            Items = choices.Select(path => path[^1].Type + "   " + string.Join(" / ", path.Select(s => s.Selector))).ToArray(),
            SelectedIndex = Math.Max(0, selected)
        };
        var apply = Tool("ApplyGuiTarget", "应用", true);
        var cancel = Tool("CancelGuiTarget", "取消");
        cancel.Shortcut = "Esc";
        apply.Height = cancel.Height = 32;
        apply.Click += (_, _) =>
        {
            if (_selected == index && list.SelectedIndex >= 0) Apply(index, choices[list.SelectedIndex]);
        };
        cancel.Click += (_, _) =>
        {
            ClearChoices();
            _tree.Context?.TryFocus(_tree);
            Status.Text = "已取消选择，原步骤保留。";
        };
        Choices.Child = Columns("*,auto", list, Bar(6, apply, cancel));
        Choices.Visible = true;
        list.Context?.TryFocus(list);
        Status.Text = "请选择目标控件，再点「应用」。";
    }

    private bool Save()
    {
        try
        {
            if (_choosePlan() is not { } file) return false;
            var bytes = Snapshot();
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write)) stream.Write(bytes);
            _savedTargets = Targets().ToArray();
            Dirty = false;
            DirtyChanged?.Invoke(false);
            Status.Text = "已另存为 " + Path.GetFileName(file);
            return true;
        }
        catch (Exception error) { Status.Text = "另存失败，请选择新文件名。 " + error.Message; return false; }
    }

    internal void AttachWindow(GuiWindow window) =>
        window.CloseRequested += request => ValueTask.FromResult(PrepareClose(request.Window));

    private CloseDecision PrepareClose(GuiWindow window)
    {
        int revision = _revision;
        if (Busy || _confirming) return CloseDecision.Cancel();
        if (!Dirty || _discardRevision == revision)
            return CloseDecision.Allow(() => !Busy && revision == _revision);

        // The close coordinator must finish its first attempt before a modal can open.
        _confirming = _dispatcher.TryPost(() => ConfirmClose(window, revision));
        return CloseDecision.Cancel();
    }

    private async void ConfirmClose(GuiWindow window, int revision)
    {
        if (window.IsClosed || Busy || revision != _revision || !Dirty) { _confirming = false; return; }
        SaveDecision decision;
        try
        {
            var prompt = new SavePrompt("退出前另存测试计划？", _plan.Title ?? _plan.Id, "另存并退出", allowDiscard: true);
            ClosePrompt = prompt.Dialog;
            decision = await prompt.Show(window).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _dispatcher.TryPost(() =>
            {
                _confirming = false;
                ClosePrompt = null;
                if (!window.IsClosed) Status.Text = "无法完成退出确认，草稿已保留。";
            });
            return;
        }
        _dispatcher.TryPost(() =>
        {
            ClosePrompt = null;
            _confirming = false;
            if (window.IsClosed || Busy || revision != _revision || decision == SaveDecision.Cancel) return;
            if (decision == SaveDecision.Save && !Save()) return;
            // Discard is valid only during this retry. A veto must leave the draft dirty.
            if (decision == SaveDecision.Discard) _discardRevision = revision;
            try { _ = window.RequestCloseAsync(); }
            finally { _discardRevision = null; }
        });
    }

    private void ClearResult()
    {
        Preview.Visible = false;
        Preview.Child = null;
        _result = null;
        _resultDigest = null;
    }

    private void ShowResult()
    {
        if (_result == null || Busy) return;
        ClearChoices();
        var back = Tool("BackToPlan", "返回计划");
        back.Shortcut = "Esc";
        back.ToolTipText = "返回测试计划 (Esc)";
        back.Click += (_, _) =>
        {
            Preview.Visible = false;
            Preview.Child = null;
            _view.IsEnabled = true;
            _view.Context?.TryFocus(_view);
            Status.Text = "已返回测试计划。";
        };
        var open = ActionKey("OpenGuiResult", "打开原图", "open");
        open.Click += (_, _) =>
        {
            try
            {
                using var file = File.OpenRead(_player.Screenshot);
                if (Convert.ToHexString(SHA256.HashData(file)) != _resultDigest)
                {
                    Status.Text = "磁盘上的截图已变化，当前预览仍为本次结果。";
                    return;
                }
                Process.Start(new ProcessStartInfo(_player.Screenshot) { UseShellExecute = true })?.Dispose();
            }
            catch (FileNotFoundException) { Status.Text = "磁盘上的截图已变化，当前预览仍为本次结果。"; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { Status.Text = "无法打开结果截图。"; }
        };
        var heading = Columns("*,auto,auto", Text($"搜索结果截图    {_result.Width} × {_result.Height}", 15, Ink), open, back);
        heading.Padding = new(12, 5);
        var image = new Image { Name = "GuiResultImage", AccessibleName = "本次运行的搜索结果", Bitmap = _result,
            Stretch = Stretch.Uniform, Margin = new(10) };
        Grid.SetRow(image, 1);
        Preview.Child = new Grid { RowSpec = "auto,*" }.Add(new Border { Child = heading, Padding = new(0), BackgroundColor = Paper }, image);
        Preview.Visible = true;
        _view.IsEnabled = false;
        Status.Text = "测试通过。按 Esc 返回测试计划。";
        back.Context?.TryFocus(back);
    }

    private async void Run()
    {
        if (Busy) return;
        ClearResult();
        SetBusy(true);
        Status.Text = "正在启动 music.net…";
        try
        {
            var digest = await _player.RunAsync(Snapshot(), message => _dispatcher.TryPost(() => Status.Text = message)).ConfigureAwait(false);
            BitmapImage? screenshot = null;
            try
            {
                using var file = File.OpenRead(_player.Screenshot);
                if (digest != null && Convert.ToHexString(await SHA256.HashDataAsync(file).ConfigureAwait(false)) == digest)
                {
                    file.Position = 0;
                    screenshot = await BitmapImage.LoadAsync(file).ConfigureAwait(false);
                }
            }
            // A local preview error does not change the verified run verdict.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            { screenshot = null; }
            _dispatcher.TryPost(() =>
            {
                _result = screenshot;
                _resultDigest = digest;
                Status.Text = _result == null ? "测试通过，但无法核对本次截图。" : "测试通过。点击「结果截图」查看搜索结果。";
                SetBusy(false);
            });
        }
        catch (Exception error)
        {
            _dispatcher.TryPost(() => { Status.Text = "测试未完成。 " + error.Message; SetBusy(false); });
        }
    }
}
