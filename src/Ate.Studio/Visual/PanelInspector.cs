using Ate.Components;
using Ate.Controls;
using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    internal IPanelHost PanelHost { get; init; } = GuiAutomationHost.Current;
    private bool _previewingPanel;

    private static string PanelIcon(PanelOperation operation) => operation switch
    {
        PanelOperation.Launch => "dc-panel",
        PanelOperation.Wait => "gui-find",
        PanelOperation.Enter => "gui-enter",
        PanelOperation.Click => "gui-click",
        PanelOperation.Read => "gui-read",
        PanelOperation.Assert => "gui-assert",
        PanelOperation.Screenshot => "gui-capture",
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static string PanelSummary(Block block)
    {
        var action = block.Panel!;
        string title = PanelActions.Resolve(action)?.Title ?? "直流监视器";
        return action.Operation switch
        {
            PanelOperation.Enter => title + " · " + (block.Input == "" ? N(block.Value) : block.Input) + " V",
            PanelOperation.Assert => $"{title} · {N(block.Low)} … {N(block.High)} {block.Unit}",
            PanelOperation.Read => title + "  →  " + block.Unit,
            PanelOperation.Click => title,
            PanelOperation.Screenshot => title + " · PNG",
            _ => $"{title} · {action.TimeoutMs} ms"
        };
    }

    private static string UnitReminder(Block block, PanelControl control) =>
        block.Panel!.Operation == PanelOperation.Assert && block.Spec == "" && control.Unit != block.Unit
            ? $"    单位从 {block.Unit} 改为 {control.Unit}，手动限值未换算，请核对上下限。" : "";

    private Func<Block,Block> PanelFields(Panel fields, Block block)
    {
        var action = block.Panel!;
        var choices = PanelActions.Controls(action.Operation);
        ComboBox? selector = null;
        fields.Add(Section("直流监视器   /   " + PanelActions.Title(action.Operation)));
        if (choices.Length == 0)
            fields.Add(Hint("仅在本机 A 工位启动一次。需安装 GUI 自动化组件并启用配套面板，运行结束时自动关闭。"));
        else
        {
            string Label(PanelControl control) => control.Title + (control.Unit == "" ? "" : " (" + control.Unit + ")") +
                "   ·   " + control.Id;
            selector = Options(fields, "目标控件", choices.Select(Label).ToArray(), Label(PanelActions.Resolve(action)!));
            selector.Name = "PanelSelector";
            selector.AccessibleName = "目标控件";
            var detail = Hint("");
            void Describe()
            {
                if (selector.SelectedIndex < 0) return;
                var target = choices[selector.SelectedIndex];
                detail.Text = target.Type + "   /   " + target.Id + UnitReminder(block, target);
                detail.ToolTipText = PanelActions.Application + "   /   " + detail.Text;
            }
            selector.SelectionChanged += (_, _) => Describe();
            Describe();

            var candidates = new Border { Name = "PanelCandidates", Visible = false };
            var note = Hint("拾取和查找会打开独立预览。按 Esc 或点击停止可取消拾取。");
            var buttons = new Grid { ColumnSpec = "*,*", Height = 34 };
            Button PreviewCommand(string name, string text, string icon, bool pick)
            {
                var button = Key(text, () => BeginPanelPreview(fields, block, candidates, note, pick));
                button.Name = name;
                button.Padding = new(2, 0);
                button.Margin = pick ? new(0, 0, 3, 0) : new(3, 0, 0, 0);
                DesktopIcons.Attach(button, icon, 18, 5);
                return button;
            }
            var picker = PreviewCommand("PanelPick", "拾取控件", "gui-pick", true);
            var browse = PreviewCommand("PanelBrowse", "查找候选", "gui-tree", false);
            Grid.SetColumn(browse, 1);
            buttons.Add(picker, browse);
            fields.Add(detail, buttons, candidates, note);
        }
        var timeout = Field(fields, "单步时限 · 100 至 30000 ms", action.TimeoutMs.ToString());
        timeout.Name = "PanelTimeout";
        timeout.AccessibleName = "界面步骤时限（毫秒）";
        return node =>
        {
            if (!int.TryParse(timeout.Text, out int ms))
                throw new InvalidDataException("界面步骤时限请填写整数毫秒。");
            var next = node with { Panel = action with { TimeoutMs = ms } };
            if (selector == null) return next;
            if (selector.SelectedIndex < 0) throw new InvalidDataException("请选择目标控件。");
            return PanelActions.WithControl(next, choices[selector.SelectedIndex]);
        };
    }

    private void BeginPanelPreview(Panel fields, Block block, Border candidates, TextBlock note, bool pick)
    {
        if (Busy) return;
        if (RemoteSelected) { Status = "拾取和查找仅支持本机，请切换到本机。"; return; }
        var source = Project;
        var name = Name.Text;
        var operation = block.Panel!.Operation;
        bool Current() => ReferenceEquals(Project, source) && Selected == block.Id && name == Name.Text &&
            ReferenceEquals(Shell.Find<ScrollViewer>("Inspector").Content, fields);
        if (!Current()) return;
        Block Draft() => _draft == null ? block : ReadDraft();
        Block before;
        try { before = Draft(); }
        catch (InvalidDataException error) { Status = error.Message; return; }

        // Never commit a pending edit just to start a preview. A successful selection and
        // its existing draft form one undoable edit, after the preview process has closed.
        void Apply(PanelControl control)
        {
            if (Busy) return;
            if (!Current())
            {
                candidates.Visible = false;
                note.Text = Status = "工程已变化，请重新查找候选控件。";
                return;
            }
            try
            {
                var next = PanelActions.WithControl(Draft(), control);
                if (next != block) ReplaceBlock(next);
                else Inspect(block); // Clear any tentative selector without creating a no-op undo entry.
                Status = $"已选中 {control.Title}    ·    {control.Type} / {control.Id}" + UnitReminder(block, control);
            }
            catch (InvalidDataException error) { note.Text = Status = error.Message; }
        }

        void Show(PanelControl[] results)
        {
            if (results.Length == 0)
            {
                note.Text = Status = pick ? "已取消拾取，保留原控件。" : "预览中没有可见的匹配控件。";
                return;
            }
            var allowed = PanelActions.Controls(operation);
            if (pick && results.Length != 1 || results.Distinct().Count() != results.Length || results.Except(allowed).Any())
                throw new InvalidDataException("预览返回的控件与当前操作不匹配。");
            if (pick) { Apply(results[0]); return; }
            note.Text = Status = $"预览已关闭。请选择匹配的控件（{results.Length} 项）。";
            var list = new Panel { Spacing = 2 };
            foreach (var control in allowed.Intersect(results))
            {
                var row = Row(control.Title + "   ·   " + control.Id, () => Apply(control), control.Id == before.Panel!.Control);
                row.Name = "PanelCandidate." + control.Id;
                row.ToolTipText = control.Type + " / " + control.Id;
                list.Add(row);
            }
            candidates.Child = list;
            candidates.Visible = true;
        }

        candidates.Child = null;
        candidates.Visible = false;
        var stop = _stop = new();
        var token = stop.Token;
        _previewingPanel = true;
        Transport();
        note.Text = Status = "正在打开直流监视器预览…";
        void Ready() => _dispatcher.TryPost(() =>
        {
            if (_stop == stop && !token.IsCancellationRequested && Current())
                note.Text = Status = pick ? "在预览中单击控件，按 Esc 取消。拾取不会触发按钮。" : "正在检查预览中的可见控件…";
        });
        Pending = Task.Run(async () =>
        {
            PanelControl[]? result = null;
            string? error = null;
            try { result = await PanelHost.PreviewAsync(operation, pick, Ready, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e) when (e is not OutOfMemoryException) { error = e.Message; }
            _dispatcher.TryPost(() =>
            {
                stop.Dispose();
                if (_stop != stop) return;
                _stop = null;
                _previewingPanel = false;
                Transport();
                try
                {
                    if (error != null) { note.Text = Status = error; Log.Write("错误", error); }
                    else if (token.IsCancellationRequested) note.Text = Status = "已取消预览，保留原控件。";
                    else if (!Current() || Draft() != before) Status = "步骤已变更，已丢弃预览结果。";
                    else Show(result!);
                }
                catch (InvalidDataException e) { note.Text = Status = e.Message; }
            });
        });
    }
}
