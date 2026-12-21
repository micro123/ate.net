using Ate.Controls;
using Ate.Views;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string?>? ChooseRemotePackage;
    private RemoteWorkspace? _targets;
    private bool RemoteSelected => _targets?.SelectedTarget == true;
    private string DisplayStation => RemoteSelected ? _targets!.Station ?? "—" : Station;
    private readonly HashSet<Guid> _remoteInvocations = [];
    private VisualProject? _namedSnapshot;
    private string? _namedDigest;
    private string? _remoteReadingSource;

    private void InitTargets()
    {
        DesktopIcons.Command(Shell,"RemoteKey","remote");
        Shell.Find<Button>("RemoteKey").Click += (_,_) => ToggleTargets();
        Shell.Find<MenuItem>("RemoteMenu").Click += (_,_) => ToggleTargets();
        Shell.Root.Observe(Control.BoundsProperty,e =>
        {
            if (e.NewValue.Width > 0 && e.NewValue.Width != e.OldValue.Width) SizeCommands(e.NewValue.Width);
        });
    }

    private void SizeCommands(float width)
    {
        var toolbar = Shell.Find<Toolbar>("MainBar");
        bool debug = InDebugLayout;
        var normalPadding = new Thickness(8, toolbar.Padding.Top, 8, toolbar.Padding.Bottom);
        const float normalSpacing = 2;
        foreach (string id in new[] { "Open","Save","Run","Check","WorkflowMcp" })
            Shell.Find<Button>(id).Visible = !debug;
        Shell.Find<Separator>("FileDivider").Visible = !debug;
        foreach (string id in new[] { "StepOver","StepOut","DebugLocate","DebugView" })
            Shell.Find<Button>(id).Visible = debug;
        // Leave room for both separators and the gaps when commands reappear at 830/918/1000.
        toolbar.Spacing = width < 1024 ? 1 : normalSpacing;
        toolbar.Padding = width < 1024 ? new Thickness(6, normalPadding.Top, 6, normalPadding.Bottom) : normalPadding;
        bool compact=width<1200;
        foreach (var id in new[] { "Undo", "Redo" }) Shell.Find<Button>(id).Visible = !debug && width >= 1110;
        foreach (var id in new[] {"New","Open","Save","Pause","Step","StepOver","StepOut","Stop","Check"})
            Shell.Find<Button>(id).Width=compact?54:60;
        Shell.Find<Button>("Target").Width=compact?86:104;
        Shell.Find<Button>("RemoteKey").Width=Shell.Find<Button>("Run").Width=compact?62:76;
        Shell.Find<Button>("WorkflowMcp").Width=compact?94:98;
        Shell.Find<Button>("Publish").Width=compact?98:106;
        Shell.Find<Button>("Scripts").Width=Shell.Find<Button>("Example").Width=compact?82:86;
        Shell.Find<Button>("Example").Visible = !debug && width >= 1000;
        Shell.Find<Button>("Scripts").Visible = !debug && width >= 918;
        Shell.Find<Button>("Publish").Visible = !debug && width >= 830;
        Shell.Find<Button>("New").Visible = !debug && width >= 800;
    }

    private void ToggleTargets()
    {
        if (_stop != null || Shell.Find<Border>("StationSettings").Visible) return;
        var host = Shell.Find<Border>("RemotePage");
        if (host.Visible) { _targets!.ClosePage(); return; }
        try
        {
            if (!Busy) CommitDraft();
            if (_targets == null)
            {
                _targets = new RemoteWorkspace(this,_dispatcher,Folder);
                host.Child = _targets;
            }
            Shell.Find<DockLayout>("Workspace").IsEnabled = false;
            Shell.Find<Grid>("DebugScreen").IsEnabled = false;
            host.Visible = true;
            _targets.Open();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Status = error.Message; }
    }

    internal void HideTargets()
    {
        Shell.Find<Border>("RemotePage").Visible = false;
        Shell.Find<DockLayout>("Workspace").IsEnabled = true;
        Shell.Find<Grid>("DebugScreen").IsEnabled = true;
        TargetChanged();
    }

    internal void TargetChanged()
    {
        UpdateHeader();
        Log.SetStations(RemoteSelected ? _targets!.Stations : StationIds);
        Transport();
    }

    internal VisualProject SnapshotForTarget() => Name.Text.Trim() == Project.Name ? Project :
        Project with { Name = Name.Text.Trim() };

    internal bool Matches(Remote.ReleaseInfo candidate)
    {
        if (_draft != null || candidate.Name != Name.Text.Trim() ||
            candidate.Format != (Project.Schema == 1 ? "ATE.NET/Visual/1" : "ATE.NET/Visual/2")) return false;
        string digest = candidate.Digest;
        if (Name.Text.Trim() == Project.Name) return ProjectDigest == digest;
        if (!ReferenceEquals(_namedSnapshot,Project) || _namedDigest == null || _namedProjectName != Name.Text.Trim())
        {
            _namedSnapshot = Project;
            _namedProjectName = Name.Text.Trim();
            _namedDigest = SnapshotForTarget().Digest();
        }
        return _namedDigest == digest;
    }
    private string? _namedProjectName;

    internal void GeneratedPackage(string file)
    {
        LastPackage = file;
        Log.Write("发布","运行包已生成    " + Path.GetFileName(file));
    }

    internal void RequestDebug(bool step)
    {
        if (!RemoteSelected || Busy || ArchivedDeck != null || _review != null || Journal != null) return;
        if (Project.HasPanel) { Status = "联合仿真仅支持本机 A 工位，请切换到本机。"; return; }
        try
        {
            CommitDraft();
            if (!_targets!.CanStart)
            { Status = "请在远程目标核对候选包、当前工程和可用工位。"; return; }
            var settings = DebugSettings();
            _targets.Start(step, settings.Breakpoints, settings.Watches);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Status = error.Message; }
    }

    internal Remote.DebugSettings DebugSettings() => new(
        _breakpoints.Select(p => new Remote.StopPoint(p.Key,p.Value.Comparison,p.Value.Threshold)).ToArray(),
        _watched.ToArray());

    private void RemoteTransport(bool history)
    {
        var remote = _targets!;
        var target = Shell.Find<Button>("Target");
        if (!history)
        {
            target.Text = "工位 " + (remote.Station ?? "—");
            target.ToolTipText = "选择远程工位    " + remote.NameOfTarget;
            target.IsEnabled = !remote.Locked;
        }
        var run = Shell.Find<Button>("Run");
        Shell.Find<MenuItem>("RunMenu").Text = "远程调试或继续";
        run.Text = "调试";
        run.IsEnabled = !Project.HasPanel && !history && remote.CanStart && _stop == null;
        Shell.Find<MenuItem>("RunMenu").IsEnabled = Shell.Find<Button>("Step").IsEnabled =
            Shell.Find<MenuItem>("StepMenu").IsEnabled = run.IsEnabled || remote.Paused;
        Shell.Find<Button>("Pause").IsEnabled = Shell.Find<MenuItem>("PauseMenu").IsEnabled = remote.CanSignal;
        Shell.Find<Button>("Stop").IsEnabled = Shell.Find<MenuItem>("StopMenu").IsEnabled =
            _stop != null || remote.CanSignal || remote.Working && !remote.Locked;
    }

    internal void StartedRemote(string station, string name)
    {
        _remoteInvocations.Clear();
        _variables.Clear();
        _preview = null;
        _viewResult = null;
        ResetMonitor();
        _liveReadings = new();
        _remoteReadingSource = name + "   /   " + station;
        _running = true;
        BeginDebug();
        if (Page == "数值监视") Refresh();
        Log.Write("开始","远程调试    " + name,station);
    }

    internal void ClearRemoteValues()
    {
        if (_remoteReadingSource == null) return;
        _remoteReadingSource = null;
        _remoteInvocations.Clear();
        _variables.Clear();
        ResetMonitor();
        if (Page == "数值监视") Refresh();
    }

    internal void Received(Remote.Sample reading)
    {
        if (!_remoteInvocations.Add(reading.InvocationId)) return;
        var node = Project.Blocks.FirstOrDefault(b => b.Id == reading.Node);
        if (node == null) return;
        var block = Project.Resolve(node);
        if (!Enum.TryParse<TestVerdict>(reading.Verdict,out var verdict)) verdict = TestVerdict.Indeterminate;
        var sample = new NodeEvent(reading.StationId,block,false,reading.Value,verdict)
        {
            Run=reading.StationRunId, Batch=reading.BatchId, Invocation=reading.InvocationId,
            Elapsed=TimeSpan.FromMilliseconds(reading.ElapsedMs)
        };
        MonitorReading(sample);
        if (block.HasOutput && !block.Wave) SetReading(block.Id,reading.Value);
        string level = verdict switch { TestVerdict.Fail => "超限", TestVerdict.Pass => "合格",
            TestVerdict.Indeterminate => "待复核", _ => "执行" };
        string limits = block.Judge ? $"   [{N(block.Low)}, {N(block.High)}]" : "";
        Log.Write(level,$"{block.Title}    {reading.Value:G7} {reading.Unit}{limits}    ·    {reading.InvocationId.ToString("N")[..8]}",
            reading.StationId,block);
    }

    internal void PausedRemote(Remote.DebugState session)
    {
        var point = session.Pause!;
        var node = Project.Blocks.FirstOrDefault(b => b.Id == point.Node);
        if (node == null) return;
        foreach (var (key,value) in point.Watches) SetReading(key,value);
        ShowPause(node, point.Input, point.Location?.Parents, point.Location?.Reason, point.InvocationId);
    }

    internal void EndedRemote(Remote.DebugState? session,string? reason)
    {
        _running = false;
        EndDebug();
        FinishMonitor(null,null);
        if (Page != "数值监视") Refresh();
        string level = session switch
        {
            { Phase:"completed",Verdict:"Pass" } => "合格",
            { Phase:"completed",Verdict:"Fail" } => "超限",
            { Phase:"cancelled" } => "停止", _ => "待复核"
        };
        Status = reason ?? $"远程    工位 {session!.StationId}    {Remote.StatusText.Phase(session.Phase)}    {level}    ·    在目标页查看本次结果";
        Log.Write(level,Status,session?.StationId ?? "");
        Transport();
    }

    internal void ShutdownTarget() => _targets?.Shutdown();
}
