using SimpleSharp.Gui.Charts;
using Ate.Visual;
using SimpleSharp.Gui;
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
    internal bool Paused => _gate != null || _targets?.Paused == true;

    private void ResetReadings()
    {
        _remoteReadingSource = null;
        ResetMonitor();
        _variables.Clear();
        _preview = null;
        var blocks = Project.Blocks.ToDictionary(b => b.Id);
        _watched.RemoveWhere(id => !blocks.ContainsKey(id));
        foreach (var (id, stop) in _breakpoints)
            if (!blocks.TryGetValue(id, out var b) || !stop.Valid(b))
                _breakpoints.Remove(id);
    }

    private void DebugControls()
    {
        void Command(string id, Action action)
        {
            Shell.Find<Button>(id).Click += (_, _) => action();
            Shell.Find<MenuItem>(id + "Menu").Click += (_, _) => action();
        }
        Command("Run", () =>
        {
            if (RemoteSelected)
            {
                if (Paused) _targets!.Signal("Continue");
                else RequestDebug(false);
            }
            else if (Paused) Resume(false);
            else Guard(Start);
        });
        Command("Stop", Stop);
        Command("Pause", () =>
        {
            if (RemoteSelected) { _targets!.Signal(Paused ? "Continue" : "Pause"); return; }
            if (!_running) return;
            if (Paused) Resume(false);
            else { _pause = true; Status = "将在下一步前暂停"; }
        });
        Command("Step", () =>
        {
            if (RemoteSelected)
            {
                if (Paused) _targets!.Signal("Step");
                else RequestDebug(true);
                return;
            }
            if (!Busy) Guard(() => { _pause = true; Start(); });
            else if (Paused) Resume(true);
        });
    }

    private void Resume(bool step)
    {
        _pause = step;
        var gate = _gate;
        _gate = null;
        Transport();
        Status = "正在仿真…";
        gate?.TrySetResult();
    }

    private string StepPath(Block step)
    {
        var names = new Stack<string>();
        names.Push(step.Title);
        while (step.Parent != "")
        {
            step = Project.Blocks.Single(b => b.Id == step.Parent);
            names.Push(step.Title);
        }
        return string.Join(" › ", names);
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
            if (_stop?.IsCancellationRequested != true) await PauseBefore(e, token);
        }
        finally { _debugGate.Release(); }
    }

    private Task PauseBefore(NodeEvent e, CancellationToken token)
    {
        if (!_pause && (!_breakpoints.TryGetValue(e.Block.Id, out var stop) || !stop.Matches(e.Value)))
        {
            if (Page is "流程图" or "数据流") _dispatcher.TryPost(() => HighlightStep(e.Block.Id));
            return Task.CompletedTask;
        }
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryPost(() =>
        {
            if (token.IsCancellationRequested) return;
            _gate = gate;
            Selected = e.Block.Id;
            HighlightStep(Selected);
            if (Shell.Find<ScrollViewer>("Board").Content is TreeDataGrid<string> table)
            {
                foreach (var b in Project.Blocks.Where(b => b.Container)) table.SetExpanded(b.Id, true);
                table.SelectedKey = Selected;
                if (table.SelectedIndex >= 0) table.ScrollIntoView(table.SelectedIndex);
            }
            if (Page != "数值监视") Inspect(e.Block);
            Transport();
            string path = StepPath(e.Block);
            Status = $"工位 {e.Station}    已暂停    {path}    输入 {e.Value:G7}";
            Log.Write("暂停", path, e.Station, e.Block);
        })) gate.TrySetCanceled();
        return gate.Task.WaitAsync(token);
    }

    private void WatchValues(Panel panel)
    {
        if (_watched.Count == 0) return;
        panel.Add(Section($"工位 {DisplayStation}   变量监视"));
        foreach (var step in Project.Blocks.Where(x => _watched.Contains(x.Id)))
        {
            string reading = _variables.TryGetValue(step.Id, out var value) ? $"{value:G7} {step.Unit}" : "等待执行";
            panel.Add(new TextBlock { Text = $"{step.Id}    {reading}", ToolTipText = step.Title,
                Wrap = false, ScrollOnOverflow = true });
        }
    }

    private void DebugProperties(Panel panel, Block b)
    {
        bool enabled = _breakpoints.TryGetValue(b.Id, out var stop);
        bool scalar = VisualBreakpoint.HasScalarInput(b);
        var comparison = new ComboBox
        {
            Items = new[] { "始终暂停", "输入 ≥", "输入 ≤", "输入 >", "输入 <" },
            SelectedIndex = stop?.Comparison ?? 0, IsEnabled = !enabled
        };
        var threshold = new TextBox { Text = N(stop?.Threshold ?? 0), IsEnabled = false, ToolTipText = "输入值或当前遍历点" };
        if (scalar)
        {
            var rule = new Grid { ColumnSpec = "*,*", Height = 32 };
            Grid.SetColumn(threshold, 1);
            rule.Add(comparison, threshold);
            comparison.SelectionChanged += (_, _) => threshold.IsEnabled = !enabled && comparison.SelectedIndex > 0;
            panel.Add(rule);
        }
        panel.Add(Row(enabled ? "●  移除断点" : "○  设置断点", () => Guard(() =>
        {
            if (!_breakpoints.Remove(b.Id))
            {
                int op = scalar ? comparison.SelectedIndex : 0;
                double limit = op > 0 ? Number(threshold) : 0;
                if (!double.IsFinite(limit)) throw new InvalidDataException("请输入有限的断点阈值");
                _breakpoints.Add(b.Id, new(op, limit));
            }
            Inspect(Project.Blocks.Single(x => x.Id == b.Id));
        })));
        if (!b.Wave && b.HasOutput)
            panel.Add(Row(_watched.Contains(b.Id) ? "移除监视" : "监视变量", () => Guard(() =>
            {
                if (!_watched.Remove(b.Id)) _watched.Add(b.Id);
                Inspect(Project.Blocks.Single(x => x.Id == b.Id));
            })));
        if (_variables.Keys.All(_watched.Contains)) return;
        panel.Add(Section("工位 " + DisplayStation + "   最近值"));
        foreach (var pair in _variables.Where(p => !_watched.Contains(p.Key)))
            panel.Add(new TextBlock { Text = $"{pair.Key}   {pair.Value:G7}", Wrap = false, ScrollOnOverflow = true });
    }
}
