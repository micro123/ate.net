using System.Globalization;
using Ate.Components;
using Ate.Visual;
using SimpleSharp.Gui.Automation.Client;
using SimpleSharp.Gui.Automation.Protocol;
using SimpleSharp.TestEngine;

namespace Ate.GuiAutomation.Runtime;

internal sealed class PanelSession(PanelInstallation install) : IPanelSession
{
    private Guid _run;
    private PanelProcess? _process;
    private bool _stopped;
    private readonly InputReceipt _input = new();
    public string Digest => install.Digest;

    internal sealed class InputReceipt
    {
        internal bool Pending { get; private set; }

        internal async Task SendAsync(Func<Task> send, Func<Task>? verify = null)
        {
            if (Pending) throw new InvalidOperationException("面板上次操作未确认。");
            Pending = true;
            try { await send().ConfigureAwait(false); }
            catch (AutomationRequestException error) when (error.Status is AutomationStatus.Blocked or AutomationStatus.Ambiguous
                or AutomationStatus.NotFound or AutomationStatus.InvalidRequest or AutomationStatus.Unavailable)
            {
                Pending = false;
                throw new TestStepException("PanelRejected", "面板拒绝了输入，请检查控件是否可操作。");
            }
            // Once accepted, even a definite rejection from a later read cannot undo this change.
            if (verify != null) await verify().ConfigureAwait(false);
            Pending = false;
        }
    }
    private int _busy;
    private (Guid Invocation, PanelControl? Control) _capture;
    internal int ProcessId => _process?.ProcessId ?? 0;

    public void Bind(Guid run)
    {
        if (_run != Guid.Empty || run == Guid.Empty || _stopped) throw new InvalidOperationException("面板会话不能重绑。");
        _run = run;
    }

    public async Task<double> ExecuteAsync(TestStepContext context, PanelAction action, double input,
        Dictionary<string,TestValue> evidence, CancellationToken token)
    {
        if (_stopped || _run == Guid.Empty || _run != context.Invocation.StationRunId ||
            context.Invocation.StationId != "A" || Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new TestStepException("PanelUnavailable", "面板会话不可用。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(action.TimeoutMs);
        try
        {
            var control = PanelActions.Resolve(action);
            var value = await Run(context, action.Operation, control, input, evidence, deadline.Token).ConfigureAwait(false);
            evidence["panelAction"] = TestValue.String(action.Operation.ToString());
            evidence["panelTarget"] = TestValue.String(action.Target);
            evidence["panelControl"] = TestValue.String(action.Control);
            evidence["panelDigest"] = TestValue.String(install.Digest);
            return value;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _stopped = true;
            if (_input.Pending) throw new TestStepException("PanelInputUnknown", "面板输入未确认，禁止继续操作。", stateKnown: false);
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            if (deadline.IsCancellationRequested) throw new TestStepException("PanelTimeout", "等待面板响应超时。");
            if (error is TestStepException or TestCaptureException) throw;
            throw new TestStepException("PanelFailure",
                $"直流监视器{_process?.Stage}失败（{error.GetType().Name}）。");
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private async Task<double> Run(TestStepContext context, PanelOperation operation, PanelControl? control, double input,
        Dictionary<string,TestValue> evidence, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (operation == PanelOperation.Launch)
        {
            if (_process != null) throw new InvalidOperationException();
            var child = _process = new PanelProcess(install);
            await context.RegisterCleanupAsync("panel.close", async (_, _) =>
            {
                _stopped = true;
                if (!await child.CloseAsync().ConfigureAwait(false) || _input.Pending)
                    throw new TestStepException("PanelExitUnconfirmed", "面板输入或退出未确认，请复核。", stateKnown: false);
            }, maximumDeviceOperations: 0).ConfigureAwait(false);
            await child.OpenAsync(token).ConfigureAwait(false);
            return 0;
        }
        if (control == null || _process == null) throw new InvalidOperationException();
        var client = _process.Client;
        var window = _process.Window;
        var path = PanelProcess.Locator(control);
        AutomationControl? state;
        while ((state = await _process.VisibleAsync(control, token).ConfigureAwait(false)) == null)
        {
            if (operation != PanelOperation.Wait) throw new TestStepException("PanelNotVisible", "目标控件不可见。");
            await Task.Delay(50, token).ConfigureAwait(false);
        }
        switch (operation)
        {
            case PanelOperation.Wait: return 0;
            case PanelOperation.Enter:
                PanelActions.CheckInput(input);
                if (state.Text.Length != 0 || state.Properties.GetValueOrDefault("read_only") is not false ||
                    state.Properties.GetValueOrDefault("password") is not false || state.Properties.GetValueOrDefault("enabled") is not true)
                    throw new TestStepException("PanelInputBlocked", "设定框须为空且可编辑，请先应用上次设定。");
                string text = input.ToString("0.######", CultureInfo.InvariantCulture);
                token.ThrowIfCancellationRequested();
                await _input.SendAsync(() => client.FocusAsync(window, path, token)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await _input.SendAsync(() => client.CommitToAsync(window, path, text, cancellationToken:token), async () =>
                {
                    if ((await _process.VisibleAsync(control, token).ConfigureAwait(false))?.Text != text)
                        throw new InvalidDataException();
                }).ConfigureAwait(false);
                evidence["panelInput"] = TestValue.Numeric(input);
                return 0;
            case PanelOperation.Click:
                token.ThrowIfCancellationRequested();
                await _input.SendAsync(() => client.ClickAsync(window, path, token)).ConfigureAwait(false);
                return 0;
            case PanelOperation.Read or PanelOperation.Assert:
                if (state.Text.Length is < 1 or > 16 ||
                    !double.TryParse(state.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
                    !double.IsFinite(value) || value is < 0 or > 31 ||
                    value.ToString("F3", CultureInfo.InvariantCulture) != state.Text)
                    throw new TestStepException("PanelNotNumeric", "控件暂未显示有效读数，请先应用电压设定。");
                return value;
            case PanelOperation.Screenshot:
                _capture = (context.Invocation.InvocationId, control);
                try
                {
                    var image = await context.ScreenshotAsync(IPanelSession.Provider, control.Id, required:true, cancellationToken:token)
                        .ConfigureAwait(false);
                    evidence["screenshot"] = TestValue.Artifact(image.ArtifactId.ToString());
                }
                finally { _capture = default; }
                return 0;
            default: throw new InvalidDataException();
        }
    }

    public async Task<TestScreenshotCapture> CaptureAsync(TestStepContext context, TestScreenshotRequest request,
        CancellationToken cancellationToken)
    {
        if (_stopped || _capture.Control is not { } control || _process == null || request.Target != control.Id ||
            context.Invocation.StationRunId != _run || request.Invocation != context.Invocation ||
            request.Invocation.InvocationId != _capture.Invocation)
            throw new TestCaptureException("此调用不允许截取面板图像。");
        var capture = await _process.Client.CaptureAsync(_process.Window, PanelProcess.Locator(control),
            Math.Min(request.MaximumBytes, 2 * 1024 * 1024), cancellationToken).ConfigureAwait(false);
        return new(capture.Png.ToArray(), "png", TestScreenshotSource.ApplicationView, DateTimeOffset.UtcNow,
            capture.Width, capture.Height, $"dc-panel/1/{install.Digest}/{control.Id}");
    }

    public async ValueTask DisposeAsync()
    {
        _stopped = true;
        if (_process != null) await _process.DisposeAsync().ConfigureAwait(false);
    }
}
