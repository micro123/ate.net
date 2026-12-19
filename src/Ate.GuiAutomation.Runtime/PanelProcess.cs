using System.Diagnostics;
using Ate.Components;
using Ate.Visual;
using Microsoft.Win32.SafeHandles;
using SimpleSharp.Gui.Automation.Client;

namespace Ate.GuiAutomation.Runtime;

// One window owned by one run or one editor preview. This type cannot attach to an external endpoint.
internal sealed class PanelProcess(PanelInstallation install) : IAsyncDisposable
{
    private SafeFileHandle? _job;
    private IDisposable? _files;
    private Process? _child;
    private AutomationClient? _client;
    private float _width, _height;
    private Task<bool>? _retirement;
    internal AutomationClient Client => _client ?? throw new InvalidOperationException("模拟面板未连接。");
    internal ulong Window { get; private set; }
    internal int ProcessId => _child?.Id ?? 0;
    internal string Stage { get; private set; } = "待启动";

    internal async Task OpenAsync(CancellationToken token)
    {
        if (_files != null || _retirement != null) throw new InvalidOperationException("不能重复启动模拟面板。");
        token.ThrowIfCancellationRequested();
        Stage = "验证文件";
        _files = install.LockFiles();
        Stage = "创建作业";
        _job = PanelJob.Create();
        var info = new ProcessStartInfo(install.Program)
        {
            UseShellExecute = false, WorkingDirectory = install.DirectoryPath,
            CreateNoWindow = true, RedirectStandardInput = true
        };
        token.ThrowIfCancellationRequested();
        Stage = "创建窗口进程";
        var child = _child = Process.Start(info) ?? throw new InvalidOperationException("无法启动模拟面板。");
        Stage = "绑定作业";
        PanelJob.Assign(_job, child);
        var name = Guid.NewGuid().ToString("N");
        token.ThrowIfCancellationRequested();
        Stage = "绑定父进程";
        await child.StandardInput.WriteLineAsync($"{Environment.ProcessId} {name}").ConfigureAwait(false);
        await child.StandardInput.FlushAsync(token).ConfigureAwait(false);
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(token);
        Stage = "连接专用管道";
        var connect = AutomationClient.ConnectPrivatePipeAsync("ate-panel-" + name, child.Id, connecting.Token);
        var exited = child.WaitForExitAsync(connecting.Token);
        if (await Task.WhenAny(connect, exited).ConfigureAwait(false) == exited) connecting.Cancel();
        try { _client = await connect.ConfigureAwait(false); }
        finally { connecting.Cancel(); }
        Stage = "核对协议能力";
        var client = Client;
        string[] required = ["ListWindows", "Inspect", "State", "Focus", "CommitTo", "ClickControl", "Input", "Capture"];
        if (child.HasExited || client.Application is not { Id: PanelActions.Application, Backend: 4, CanCapture: true } ||
            client.Application.ProcessId != child.Id || !client.SupportsPick ||
            client.Session is not { Generation: > 0, RetiresInput: true, SupportsTargetedText: true } ||
            required.Any(key => !client.Capabilities.Operations.ContainsKey(key)) ||
            client.Capabilities.Inputs.GetValueOrDefault("Cancel", -1) != 6)
            throw new InvalidDataException("模拟面板身份或操作能力不匹配。");
        Stage = "核对窗口";
        var windows = await client.ListWindowsAsync(token).ConfigureAwait(false);
        if (windows is not [{ OwnerId: 0, Kind: 0, Id: > 0, InputBlocked: false, Title: PanelActions.Window } window])
            throw new InvalidDataException("无法唯一定位模拟面板窗口。");
        Window = window.Id;
        (_width, _height) = (window.Width, window.Height);
        Stage = "操作控件";
    }

    internal static AutomationLocatorStep[] Locator(PanelControl control) =>
        [new(LocatorRelation.Descendant, control.Type, control.Id, true)];

    internal async Task<AutomationControl?> VisibleAsync(PanelControl control, CancellationToken token)
    {
        var state = await Client.ReadStateAsync(Window, Locator(control), token).ConfigureAwait(false);
        if (state == null || !state.Visible || state.Properties.GetValueOrDefault("effective_visible") is not true) return null;
        if (state.Type != control.Type || state.Properties.GetValueOrDefault("automation_id") as string != control.Id)
            throw new InvalidDataException("模拟面板控件已变化。");
        if (state.Bounds is not { Width: > 0, Height: > 0, X: >= 0, Y: >= 0 } bounds ||
            bounds.X + bounds.Width > _width || bounds.Y + bounds.Height > _height) return null;
        return state;
    }

    internal Task<bool> CloseAsync() => _retirement ??= RetireAsync();

    private async Task<bool> RetireAsync()
    {
        bool clean = true;
        try
        {
            if (_client is { } client)
            {
                try
                {
                    using var deadline = new CancellationTokenSource(1500);
                    // A cancelled in-flight read retires the entire protocol stream. In that case the child
                    // must still acknowledge normal process exit. The session separately rejects any uncertain write.
                    var cancelled = client.Disconnected.IsCompletedSuccessfully && client.Disconnected.Result is OperationCanceledException;
                    if (Window != 0 && !cancelled) await client.CancelInputAsync(Window, deadline.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OutOfMemoryException) { clean = false; }
                finally { await client.DisposeAsync().ConfigureAwait(false); }
            }
            if (_child is { } child)
            {
                if (child.HasExited) return false;
                child.StandardInput.Close();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                clean &= child.ExitCode == 0;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { clean = false; }
        finally
        {
            _job?.Dispose();
            try
            {
                if (_child is { HasExited: false } child)
                {
                    clean = false;
                    // Assignment itself can fail, before the job owns this exact process.
                    try { child.Kill(); } catch (InvalidOperationException) { }
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
            }
            finally
            {
                _child?.Dispose();
                _files?.Dispose();
                _child = null;
                _client = null;
            }
        }
        return clean;
    }

    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);
}
