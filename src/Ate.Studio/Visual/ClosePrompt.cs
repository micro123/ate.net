using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private bool _closePrompting;
    private Func<bool>? _discardOnce;
    internal ContentDialog? ClosePrompt { get; private set; }

    internal void AttachWindow(GuiWindow window)
    {
        Shell.Find<MenuItem>("ExitMenu").Click += (_, _) => window.RequestClose();
        window.CloseRequested += request => ValueTask.FromResult(PrepareClose(request));
        window.Closed += (_, _) => { ShutdownTarget(); LeaveMonitor(); LeaveDesigner(); };
    }

    private CloseDecision PrepareClose(CloseRequest request)
    {
        var discard = _discardOnce;
        _discardOnce = null;
        bool CanExit() => !Busy || _targets?.CanCloseOffline == true;
        if (!CanExit()) { Stop(); Status = "正在停止，请稍后关闭"; return CloseDecision.Cancel(); }
        try { CommitDraft(); }
        catch (Exception e) { Status = e.Message; return CloseDecision.Cancel(); }
        var digest = ProjectDigest;
        var name = Name.Text;
        if (Dirty)
        {
            if (discard?.Invoke() != true)
            {
                PromptClose(request.Window, digest, name);
                Status = "请选择是否保存当前工程的修改";
                return CloseDecision.Cancel();
            }
            // Another participant can still veto this attempt. Remove only the copy
            // belonging to a confirmed discard, after the window actually closes.
            void Discard(object? sender, EventArgs e) => DiscardCheckpoint();
            request.Window.Closed += Discard;
            request.Cancellation.Register(() => request.Window.Closed -= Discard);
        }
        SaveWorkspace();
        return CloseDecision.Allow(() => CanExit() && _draft == null && ProjectDigest == digest && Name.Text == name);
    }

    private void PromptClose(GuiWindow window, string digest, string name)
    {
        if (_closePrompting) return;
        _closePrompting = true;
        // A modal cannot open while the close coordinator is preparing the window.
        _dispatcher.TryPost(() => ShowClosePrompt(window, digest, name, null));
    }

    private void ShowClosePrompt(GuiWindow window, string digest, string name, string? error)
    {
        if (window.IsClosed || ProjectDigest != digest || Name.Text != name)
        {
            _closePrompting = false;
            return;
        }
        try
        {
            int choice = 0;
            var dialog = new ContentDialog
            {
                Title = "退出 Studio 前保存工程？",
                PrimaryButtonText = "",
                SecondaryButtonText = "",
                PreferredSize = new(540, 226)
            };
            var save = Row("保存并退出", () => { choice = 1; dialog.Dismiss(); }, true);
            save.Width = 112;
            save.NormalColor = save.BorderColor = Color.FromRgb(0x075FAB);
            save.Foreground = Color.White;
            save.HoverColor = Color.FromRgb(0x075599);
            var discard = Row("不保存退出", () => { choice = 2; dialog.Dismiss(); });
            discard.Width = 112;
            var cancel = Row("取消", () => { choice = 3; dialog.Dismiss(); });
            cancel.Width = 76;
            var actions = new Panel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = Alignment.End };
            actions.Add(discard, cancel, save);
            var content = new Panel { Spacing = 14 };
            if (error != null)
                content.Add(new TextBlock { Text = "保存失败：" + error, Wrap = true, Foreground = Color.FromRgb(0xB42339) });
            content.Add(new TextBlock
            {
                Text = $"“{Name.Text}”有未保存的修改。请选择保存后退出、不保存直接退出，或取消并返回编辑器。",
                Wrap = true
            }, actions);
            dialog.Content = content;
            ClosePrompt = dialog;
            var task = dialog.ShowOverlayAsync(window);
            _ = task.ContinueWith(done => _dispatcher.TryPost(() =>
            {
                ClosePrompt = null;
                if (window.IsClosed) return;
                if (!done.IsCompletedSuccessfully)
                {
                    _closePrompting = false;
                    Status = "无法完成退出确认    " + (done.Exception?.GetBaseException().Message ?? "对话框已关闭");
                    return;
                }
                if (Busy && _targets?.CanCloseOffline != true || _draft != null || ProjectDigest != digest || Name.Text != name)
                {
                    _closePrompting = false;
                    Status = "确认期间内容有变化，请重新检查后再退出";
                    return;
                }
                if (choice == 1)
                {
                    try
                    {
                        Save();
                    }
                    catch (Exception e)
                    {
                        Status = e.Message;
                        Log.Write("错误", "保存失败    " + e.Message);
                        ShowClosePrompt(window, digest, name, e.Message);
                        return;
                    }
                }
                else if (choice != 2)
                {
                    _closePrompting = false;
                    Status = "已取消退出";
                    return;
                }
                _closePrompting = false;
                // An owned window may delay or cancel before our handler runs.
                Task<CloseResult>? retry = null;
                if (choice == 2)
                    _discardOnce = () => retry?.IsCompleted != true && ProjectDigest == digest && Name.Text == name;
                try { retry = window.RequestCloseAsync(); }
                catch (Exception e)
                {
                    _discardOnce = null;
                    Status = e.Message;
                }
            }), TaskScheduler.Default);
        }
        catch (Exception e)
        {
            ClosePrompt = null;
            _closePrompting = false;
            Status = "无法显示退出确认    " + e.Message;
        }
    }
}
