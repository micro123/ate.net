using SimpleSharp.Gui.Charts;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private readonly HashSet<string> _breakpoints = [];
    private readonly Dictionary<string, double> _variables = [];
    private volatile bool _pause;
    private TaskCompletionSource? _gate;
    internal bool Paused => _gate != null;

    private void DebugControls()
    {
        Shell.Find<Button>("Pause").Click += (_, _) =>
        {
            if (Paused) Resume(false);
            else { _pause = true; Status = "将在下一步前暂停"; }
        };
        Shell.Find<Button>("Step").Click += (_, _) =>
        {
            if (!Busy) Guard(() => { _pause = true; Start(); });
            else Resume(true);
        };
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

    private Task Before(NodeEvent e, CancellationToken token)
    {
        if (!_pause && !_breakpoints.Contains(e.Block.Id))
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
            Inspect(e.Block);
            Transport();
            string path = StepPath(e.Block);
            Status = $"工位 {e.Station}    已暂停    {path}    输入 {e.Value:G7}";
            Log.Write("暂停", path, e.Station, e.Block);
        })) gate.TrySetCanceled();
        return gate.Task.WaitAsync(token);
    }

    private void DebugProperties(Panel panel, Block b)
    {
        panel.Add(Row(_breakpoints.Contains(b.Id) ? "●  移除断点" : "○  设置断点", () => Guard(() =>
        {
            if (!_breakpoints.Remove(b.Id)) _breakpoints.Add(b.Id);
            Inspect(Project.Blocks.Single(x => x.Id == b.Id));
        })));
        if (_variables.Count == 0) return;
        panel.Add(Section("工位 " + Station + "   最近值"));
        foreach (var pair in _variables)
            panel.Add(new TextBlock { Text = $"{pair.Key}   {pair.Value:G7}", Wrap = false, ScrollOnOverflow = true });
    }
}
