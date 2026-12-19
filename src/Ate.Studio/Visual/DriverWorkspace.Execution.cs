using Ate.Scripts;
using Ate.Simulation;

namespace Ate.Views;

internal sealed partial class DriverWorkspace
{
    private CancellationTokenSource? _stop;
    private TaskCompletionSource<DebugAction>? _pause;
    private int _line;
    internal bool Busy => _stop != null;
    internal bool Paused => _pause != null;

    private void Toggle(int line)
    {
        if (Busy) return;
        if (!_points.Remove(line))
        {
            if (_points.Count >= 64) { Status("最多 64 个断点。", false); return; }
            _points.Add(line);
        }
        Status(_points.Count == 0 ? "已清除断点。" : "断点行    " + string.Join("、", _points.Order()));
        Refresh();
    }

    private Task<DebugAction> Pause(ScriptPause pause, CancellationToken token)
    {
        var gate = new TaskCompletionSource<DebugAction>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryPost(() =>
        {
            if (token.IsCancellationRequested || !Busy) { gate.TrySetCanceled(); return; }
            _pause = gate;
            _line = pause.Line;
            _editor.SelectLine(pause.Line);
            _editor.Reveal();
            Status($"{pause.Reason}    第 {pause.Line} 行    等待单步或继续");
            var names = _watches.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var watches = names.Zip(pause.Watches, (n, v) => $"监视    {n} = {v}");
            _log.Text = string.Join("\n", watches.Append("局部变量    " + pause.Variables).Append(pause.Stack));
            Refresh();
        })) gate.TrySetCanceled();
        return gate.Task.WaitAsync(token);
    }

    private void Resume(DebugAction action)
    {
        var gate = _pause;
        if (gate == null) return;
        _pause = null;
        _line = 0;
        Status("正在调试…");
        Refresh();
        gate.TrySetResult(action);
    }

    private void Start(bool connectOnly)
    {
        if (Busy) return;
        var draft = Snapshot();
        var watches = _watches.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var points = _points.Select(line => new SourceBreakpoint(draft.DebugFile, line)).ToArray();
        var debug = connectOnly || points.Length == 0 ? null : new DebugPoint(new(points, watches), Pause);
        var view = (DriverView)_view.SelectedIndex;
        var stop = _stop = new CancellationTokenSource();
        _traceTitle.Text = view switch
        {
            DriverView.Text => "模拟通信 · 文本",
            DriverView.Hex => "模拟通信 · HEX",
            _ => "调试与通信"
        };
        _log.Text = "";
        Status(connectOnly ? "正在核验驱动和模拟连接…" : "正在调试    " + draft.Method);
        Refresh();
        _ = Task.Run(async () =>
        {
            ProbeReport report;
            try { report = await new DriverProbe(draft).RunAsync(_storage, connectOnly, stop.Token, view, debug); }
            catch (OperationCanceledException) { report = new(false, "已取消调试，会话已退出。", ""); }
            catch (Exception error)
            {
                string description = error is InvalidDataException ? error.Message : error.GetType().Name;
                report = new(false, "调试未完成，请核对驱动和模拟配置。", description);
            }
            _dispatcher.TryPost(() =>
            {
                stop.Dispose();
                _stop = null;
                _pause = null;
                _line = 0;
                _log.Text = report.Log;
                _view.SelectedIndex = 0;
                Status(report.Summary, report.Passed);
                Refresh();
            });
        });
    }
}
