using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    // Mount may dispose the component before our Closed handler runs.
    private GuiWindow? _window;
    private bool _windowClosed;
    private bool ViewClosed => _windowClosed || Shell.IsDisposed;
    private bool _closePrompting;
    private Func<bool>? _discardOnce;
    internal ContentDialog? ClosePrompt { get; private set; }

    private void UpdateCloseCommand()
    {
        Shell.Find<MenuItem>("CloseProjectMenu").IsEnabled = !Busy && !Shell.Find<Border>("RemotePage").Visible &&
            (!BlankProject || Dirty || _draft != null);
    }

    internal void AttachWindow(GuiWindow window)
    {
        _window = window;
        Shell.Find<MenuItem>("ExitMenu").Click += (_, _) => window.RequestClose();
        window.CloseRequested += request => ValueTask.FromResult(PrepareClose(request));
        window.Closed += (_, _) =>
        {
            _windowClosed = true;
            InstrumentsEditor?.Cancel();
            Workflows?.Dispose();
            StopSharing();
            CloseData();
            ShutdownTarget();
            LeaveMonitor();
            LeaveDesigner();
        };
    }

    private void CloseProject()
    {
        if (_closePrompting) return;
        if (!Dirty) { ReturnToStart(); return; }
        if (_window == null) throw new InvalidOperationException("无法打开保存确认。");
        _closePrompting = true;
        ShowClosePrompt(_window, ProjectDigest, Name.Text, null, projectOnly:true);
    }

    private void ReturnToStart()
    {
        if (_path is { } file)
        {
            _documents.Remove(file);
            _openFiles.Remove(file);
        }
        Replace(new("Untitled", []), null, saveCurrent:false);
        DiscardCheckpoint();
        Status = "已关闭工程。可从「文件」菜单重新打开。";
    }

    private CloseDecision PrepareClose(CloseRequest request)
    {
        if (Workflows?.Editing == true)
        {
            Status="请先保存或取消工作流编辑，再退出。";
            return CloseDecision.Cancel();
        }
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

    private void ShowClosePrompt(GuiWindow window, string digest, string name, string? error, bool projectOnly = false)
    {
        if (window.IsClosed || ProjectDigest != digest || Name.Text != name)
        {
            _closePrompting = false;
            return;
        }
        try
        {
            var prompt = projectOnly
                ? new SavePrompt("关闭前保存工程更改？", name, "保存并关闭", true, error, "不保存关闭")
                : new SavePrompt("退出前保存工程更改？", name, "保存并退出", true, error);
            ClosePrompt = prompt.Dialog;
            var task = prompt.Show(window);
            _ = task.ContinueWith(done => _dispatcher.TryPost(() =>
            {
                ClosePrompt = null;
                if (window.IsClosed) return;
                if (!done.IsCompletedSuccessfully)
                {
                    _closePrompting = false;
                    Status = "无法完成关闭确认    " + (done.Exception?.GetBaseException().Message ?? "对话框已关闭");
                    return;
                }
                if (Busy && _targets?.CanCloseOffline != true || _draft != null || ProjectDigest != digest || Name.Text != name)
                {
                    _closePrompting = false;
                    Status = "确认期间内容有变化，请重新检查后再关闭";
                    return;
                }
                var choice=done.Result;
                if (choice == SaveDecision.Save)
                {
                    try
                    {
                        Save();
                    }
                    catch (Exception e)
                    {
                        Status = e.Message;
                        Log.Write("错误", "保存失败    " + e.Message);
                        ShowClosePrompt(window, digest, name, e.Message, projectOnly);
                        return;
                    }
                }
                else if (choice != SaveDecision.Discard)
                {
                    _closePrompting = false;
                    Status = projectOnly ? "已取消关闭工程" : "已取消退出";
                    return;
                }
                _closePrompting = false;
                if (projectOnly)
                {
                    Guard(ReturnToStart);
                    return;
                }
                // An owned window may delay or cancel before our handler runs.
                Task<CloseResult>? retry = null;
                if (choice == SaveDecision.Discard)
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
            Status = "无法显示关闭确认    " + e.Message;
        }
    }
}
