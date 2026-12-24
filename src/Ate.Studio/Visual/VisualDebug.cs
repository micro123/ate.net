using Ate.Visual;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private readonly Dictionary<string, VisualBreakpoint> _breakpoints = [];
    private readonly HashSet<string> _watched = [];
    private readonly Dictionary<string, double> _variables = [];
    private volatile bool _pause;
    private TaskCompletionSource? _gate;
    private VisualPosition? _position;
    private int? _next;
    internal bool Paused => _gate != null || _targets?.Paused == true;

    private void ResetReadings()
    {
        _remoteReadingSource = null;
        ResetMonitor();
        _variables.Clear();
        _preview = null;
        var blocks = Project.Blocks.ToDictionary(b => b.Id);
        _watched.RemoveWhere(id => !blocks.TryGetValue(id, out var b) || !b.HasOutput || b.Wave);
        foreach (var (id, stop) in _breakpoints)
            if (!blocks.TryGetValue(id, out var b) || !stop.Valid(Project, b))
                _breakpoints.Remove(id);
    }

    private void DebugControls()
    {
        void Command(string id, Action action)
        {
            Shell.Find<Button>(id).Click += (_, _) => action();
            Shell.Find<MenuItem>(id + "Menu").Click += (_, _) => action();
        }
        Command("Run", () => Advance(VisualStep.Continue));
        Command("Stop", Stop);
        Command("Pause", () =>
        {
            if (Paused) Advance(VisualStep.Continue);
            else if (RemoteSelected) _targets!.Signal("Pause");
            else if (_running) { _pause = true; Status = "将在下一步前暂停"; }
        });
        Command("Step", () => Advance(VisualStep.Into));
        Command("StepOver", () => Advance(VisualStep.Over));
        Command("StepOut", () => Advance(VisualStep.Out));
        Shell.Find<MenuItem>("TogglePointMenu").Click += (_, _) => ToggleBreakpoint(Selected);
        Shell.Find<MenuItem>("EditPointMenu").Click += (_, _) => OpenBreakpointEditor();
        Shell.Find<Button>("DebugLocate").Click += (_, _) => ShowDebugPage("测试序列", _currentStep);
        Shell.Find<Button>("DebugView").Click += (_, _) => ShowDebugPage(Page == "数值监视" ? "测试序列" : "数值监视", _currentStep);
    }

    private void Advance(VisualStep step)
    {
        if (!Busy)
        {
            if (step == VisualStep.Out) return;
            if (RemoteSelected) RequestDebug(step != VisualStep.Continue);
            else Guard(() => { _next = step == VisualStep.Continue ? null : 0; Start(); });
            return;
        }
        if (!Paused) return;
        if (RemoteSelected)
        {
            _targets!.Signal(step switch
            {
                VisualStep.Into => "Step", VisualStep.Over => "StepOver",
                VisualStep.Out => "StepOut", _ => "Continue"
            });
            return;
        }
        var gate = _gate!;
        _next = _position!.Next(step);
        _pause = false;
        _position = null;
        _gate = null;
        RunningDebug();
        Transport();
        Status = "正在" + OperationLabel + "…";
        gate.TrySetResult();
    }

    private void HighlightStep(string id)
    {
        if (Page is "流程图" or "数据流" && Shell.Find<ScrollViewer>("Board").Content is NodeGraph graph)
            graph.SelectedNodeId = id;
    }

    private readonly SemaphoreSlim _debugGate = new(1);
    private async Task Before(NodeEvent e, CancellationToken token)
    {
        // Concurrent branches share one visible stepper. Never lose a pending breakpoint.
        await _debugGate.WaitAsync(token);
        try
        {
            if (_stop?.IsCancellationRequested == true) return;
            var position = e.Position!;
            bool hit = _breakpoints.TryGetValue(e.Block.Id, out var stop) && stop.Matches(e.Value);
            if (!_pause && !position.ShouldPause(_next, hit))
            {
                if (Page is "流程图" or "数据流") _dispatcher.TryPost(() => HighlightStep(e.Block.Id));
                return;
            }
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcher.TryPost(() =>
            {
                if (token.IsCancellationRequested) return;
                _gate = gate;
                _position = position;
                string reason = hit ? stop!.Comparison == 0 ? "breakpoint" : "condition" :
                    _pause ? "manual" : "step";
                _pause = false;
                _next = null;
                ShowPause(e.Block, e.Value, position.Parents, reason);
                if(e.Variables!=null) DebugPanel!.ProgramValues.Text=e.Variables;
            })) gate.TrySetCanceled();
            await gate.Task.WaitAsync(token);
        }
        finally { _debugGate.Release(); }
    }
}
