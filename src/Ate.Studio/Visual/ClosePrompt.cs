using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private bool _closePrompting;
    private bool _exitWithoutSaving;
    internal ContentDialog? ClosePrompt { get; private set; }

    private void PromptClose()
    {
        if (_closePrompting) return;
        _closePrompting = true;
        var digest = ProjectDigest;
        var name = Name.Text;
        _dispatcher.TryPost(() => ShowClosePrompt(digest, name, null));
    }

    private void ShowClosePrompt(string digest, string name, string? error)
    {
        if (_exitWithoutSaving)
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
            var task = Window != null ? dialog.ShowOverlayAsync(Window) : dialog.ShowAsync(Shell.Root);
            _ = task.ContinueWith(done => _dispatcher.TryPost(() =>
            {
                ClosePrompt = null;
                if (!done.IsCompletedSuccessfully)
                {
                    _closePrompting = false;
                    Status = "无法完成退出确认    " + (done.Exception?.GetBaseException().Message ?? "对话框已关闭");
                    return;
                }
                if (ProjectDigest != digest || Name.Text != name)
                {
                    _closePrompting = false;
                    Status = "确认期间内容有变化，请重新检查后再退出";
                    return;
                }
                if (choice == 1)
                {
                    try
                    {
                        CommitDraft();
                        Save();
                    }
                    catch (Exception e)
                    {
                        Status = e.Message;
                        Log.Write("错误", "保存失败    " + e.Message);
                        ShowClosePrompt(digest, name, e.Message);
                        return;
                    }
                    _closePrompting = false;
                    if (!RequestExit()) Status = "已保存，请再次退出";
                }
                else if (choice == 2)
                {
                    _exitWithoutSaving = true;
                    if (!RequestExit())
                    {
                        _exitWithoutSaving = false;
                        _closePrompting = false;
                    }
                }
                else
                {
                    _closePrompting = false;
                    Status = "已取消退出";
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

    private bool RequestExit()
    {
        if (Exit == null) return false;
        try
        {
            Exit();
            return true;
        }
        catch (Exception e)
        {
            Status = e.Message;
            return false;
        }
    }
}
