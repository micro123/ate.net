using Ate.Views;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private bool InDebugLayout => Shell.Find<Grid>("DebugScreen").Visible;
    internal DebugInspector? DebugPanel { get; private set; }
    private string? _returnPage;
    private string? _currentStep;
    private string[] _callers = [];
    private bool _parallel;
    private bool _markersEditable;

    // The editor and debugger own separate dock trees. Move the live controls
    // between hosts so graph camera, log filters and monitor cursor survive.
    private void DebugLayout(bool active)
    {
        void Move(string name)
        {
            var from = Shell.Find<Border>((active ? "Editor" : "Debug") + name);
            var to = Shell.Find<Border>((active ? "Debug" : "Editor") + name);
            var child = from.Child;
            from.Child = null;
            to.Child = child;
        }
        if (Shell.Find<ScrollViewer>("Board").Content is NodeGraph graph)
        {
            // Resizing changes the world coordinate at the viewport center.
            // Reapply the camera once, keeping the newly selected instruction.
            var view = graph.CaptureViewState();
            IDisposable? changed = null;
            changed = graph.Observe(Control.BoundsProperty, e =>
            {
                if (e.NewValue.IsEmpty || e.OldValue.Size == e.NewValue.Size) return;
                changed!.Dispose();
                graph.TryRestoreViewState(graph.CaptureViewState() with
                    { RootCamera = view.RootCamera, ScopeCameras = view.ScopeCameras });
            });
        }
        Move("Board");
        Move("Output");
        Shell.Find<DockLayout>("Workspace").Visible = !active;
        Shell.Find<Grid>("DebugScreen").Visible = active;
        SizeCommands(Shell.Root.Bounds.Width);
    }

    private void BeginDebug()
    {
        if (InDebugLayout) return;
        _parallel = Project.Blocks.Any(b => b.Kind == BlockKind.Parallel);
        DebugPanel = new DebugInspector(Project, _watched, id => ShowDebugPage("测试序列",id), ToggleWatch, FocusBreakpoint);
        Shell.Find<Border>("DebugHost").Child = DebugPanel;
        foreach (var (id,value) in _variables) DebugPanel.SetReading(id,value);
        ShowPoints();
        Shell.Find<TextBlock>("DebugPath").Text = "等待第一次暂停";
        Shell.Find<TextBlock>("DebugInput").Text = "";
        DebugLayout(true);
        if (Page is not ("测试序列" or "流程图" or "数据流" or "数值监视"))
        {
            _returnPage = Page;
            Page = "测试序列";
            Refresh();
        }
        RunningDebug();
    }

    private void EndDebug()
    {
        if (!InDebugLayout) return;
        _currentStep = null;
        _callers = [];
        DebugLayout(false);
        Shell.Find<Border>("DebugHost").Child = null;
        DebugPanel = null;
        UpdateMarkers();
        if (_returnPage != null)
        {
            Page = _returnPage;
            _returnPage = null;
            Refresh();
        }
    }

    private bool EditStops => !Busy || Paused && (!RemoteSelected ||
        _targets is { Signalling:false } remote && remote.Supports("DebugSettings"));

    private void DebugTransport(bool overlay)
    {
        bool active = InDebugLayout;
        if (_markersEditable != EditStops)
        {
            _markersEditable = EditStops;
            UpdateMarkers();
        }
        bool canEdit = EditStops && !overlay && (active || Page is "测试序列" or "积木" or "流程图" or "数据流")
            && Project.Blocks.Any(b => b.Id == Selected);
        Shell.Find<MenuItem>("TogglePointMenu").IsEnabled = canEdit;
        Shell.Find<MenuItem>("EditPointMenu").IsEnabled = canEdit;
        bool waiting = RemoteSelected && _targets!.Signalling;
        if (waiting)
        {
            Shell.Find<Button>("Step").IsEnabled = Shell.Find<MenuItem>("StepMenu").IsEnabled = false;
            Shell.Find<Button>("Pause").IsEnabled = Shell.Find<MenuItem>("PauseMenu").IsEnabled = false;
            Shell.Find<MenuItem>("RunMenu").IsEnabled = false;
        }
        bool canStep = Shell.Find<Button>("Step").IsEnabled;
        bool over = RemoteSelected ? _targets!.Supports("StepOver") : !_parallel;
        bool exit = RemoteSelected ? _targets!.Supports("StepOut") && _callers.Length > 0 : !_parallel && _position?.Return != null;
        Shell.Find<Button>("StepOver").IsEnabled = Shell.Find<MenuItem>("StepOverMenu").IsEnabled = canStep && (!Busy || over);
        Shell.Find<Button>("StepOut").IsEnabled = Shell.Find<MenuItem>("StepOutMenu").IsEnabled = canStep && Paused && exit;
        if (!active) return;
        Shell.Find<DockItem>("DebugDocument").Title = Page;
        Shell.Find<Button>("DebugView").Text = Page == "数值监视" ? "测试序列" : "数值监视";
        Shell.Find<Button>("DebugLocate").IsEnabled = Paused && _currentStep != null && !overlay;
        Shell.Find<Button>("DebugView").IsEnabled = !overlay;
        DebugPanel!.AllowChanges(canEdit, Selected);
        if (RemoteSelected && _targets!.Stale)
            Shell.Find<TextBlock>("DebugState").Text = "连接中断 · 数据已过期";
    }

    internal void RunningDebug()
    {
        _currentStep = null;
        _callers = [];
        Shell.Find<TextBlock>("DebugState").Text = $"工位 {DisplayStation}    运行中";
        Shell.Find<TextBlock>("DebugInput").Text = "";
        UpdateMarkers();
    }

    private void ShowPause(Block node, double input, string[]? parents, string? reason, Guid? invocation = null)
    {
        BeginDebug();
        _currentStep = node.Id;
        _callers = parents ?? [];
        string title = reason switch
        {
            "condition" => "条件断点", "breakpoint" => "命中断点", "step" => "单步暂停",
            "disconnected" => "断连暂停", _ => "已暂停"
        };
        string path = string.Join(" › ", _callers.Select(IdTitle).Append(node.Title));
        bool scalar = VisualBreakpoint.HasScalarInput(node);
        string unit = node.Loop ? node.Unit : Project.Blocks.FirstOrDefault(b => b.Id == node.Input)?.Unit ?? "";
        string value = scalar ? $"输入 {input:G7} {unit}".TrimEnd() : "";
        Shell.Find<TextBlock>("DebugState").Text = $"工位 {DisplayStation}    {title}";
        var heading = Shell.Find<TextBlock>("DebugPath");
        heading.ToolTipText = heading.Text = path;
        Shell.Find<TextBlock>("DebugInput").Text = value;
        Selected = node.Id;
        if (Page == "测试序列") RevealStep(node.Id);
        else if (Page != "数值监视") { HighlightStep(node.Id); Inspect(node); }
        UpdateMarkers();
        DebugPanel!.PauseAt(node.Id, _callers);
        Transport();
        string target = RemoteSelected ? $"远程  {_targets!.NameOfTarget}    " : "";
        Status = $"{target}工位 {DisplayStation}    已暂停    {path}    {value}".TrimEnd();
        string suffix = invocation.HasValue ? "    ·    " + invocation.Value.ToString("N")[..8] : "";
        Log.Write("暂停", $"{path}    {value}{suffix}".TrimEnd(), DisplayStation, node);
    }

    private void SetReading(string id, double value)
    {
        _variables[id] = value;
        DebugPanel?.SetReading(id,value);
    }

    private string IdTitle(string id) => Project.Blocks.FirstOrDefault(b => b.Id == id)?.Title ?? id;

    private void ShowDebugPage(string page, string? step)
    {
        if (!InDebugLayout) return;
        string status = Status;
        if (Page != page) { Page = page; Refresh(); }
        if (page == "测试序列" && step != null) RevealStep(step);
        Status = status;
    }

    private void RevealStep(string id)
    {
        if (Shell.Find<ScrollViewer>("Board").Content is not TreeDataGrid<string> table) return;
        var block = Project.Blocks.Single(b => b.Id == id);
        var parents = new Stack<string>();
        for (var b = block; b.Parent != ""; b = Project.Blocks.Single(p => p.Id == b.Parent))
            parents.Push(b.Parent);
        foreach (var parent in parents) table.SetExpanded(parent, true);
        table.SelectedKey = id;
        if (table.SelectedIndex >= 0) table.ScrollIntoView(table.SelectedIndex);
        Inspect(block);
    }

    private void ShowPoints()
    {
        if (DebugPanel == null) return;
        DebugPanel.PointCount.Text = $"断点    {_breakpoints.Count}";
        var rows = new EditorList("breakpoints") { Spacing = 0 };
        if (_breakpoints.Count == 0) rows.Add(Hint("单击行首圆圈或按 F9 设置断点。"));
        foreach (var b in Project.Blocks.Where(b => _breakpoints.ContainsKey(b.Id)))
        {
            var point = _breakpoints[b.Id];
            var title = StudioUi.Text(b.Title,14,StudioUi.Body,false);
            var rule = StudioUi.Text(Describe(point),14,StudioUi.Danger,false);
            title.ScrollOnOverflow = rule.ScrollOnOverflow = true;
            var cells = StudioUi.Columns("*,*",title,rule);
            cells.Padding = new(10,0);
            var key = StudioUi.Link($"{b.Title}    ·    {rule.Text}", () => ShowDebugPage("测试序列", b.Id), cells);
            key.Height = 29;
            key.ToolTipText = key.Text;
            rows.Add(key);
        }
        rows.Show(DebugPanel.PointsView);
    }
}
