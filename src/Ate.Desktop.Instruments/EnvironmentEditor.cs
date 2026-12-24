using Ate.Devices;
using Ate.Instruments.Fy3900;
using Ate.Instruments.Zus;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Desktop;

internal sealed record InstrumentTarget(ExecutionSelection Selection, string Station, string Serial, string Host, string Port)
{
    internal bool Live => Selection.Local != null;
    internal string Label => (Live ? "实测" : "仿真") + (Selection.Partial ? " · 部分 " + Selection.Coverage : "");
    internal void Validate(VisualProject project, string station)
    {
        Selection.Validate(project);
        if (Station != station) throw new InvalidDataException("已切换工位，请重新检查测试环境。");
    }
}

internal sealed record EnvironmentDraft(string ProjectHash, string Station, bool Physical, string Serial, string Host,
    string Port, bool Partial, string[] Selected, LocalInstruments? Connection);

// The same hosted form is used by Studio and desktop Runner. No automatic writes, no persistent grants.
internal sealed partial class EnvironmentEditor : ContainerControl
{
    private readonly VisualProject _project;
    private readonly string _station;
    private readonly TestRequirements _requirements;
    private readonly Action<InstrumentTarget?> _applied;
    private readonly Dictionary<string,CheckBox> _checks = [];
    private readonly HashSet<string> _chosen = [];
    private LocalInstruments? _local;
    private ExecutionSelection? _ready;
    private CancellationTokenSource? _probe;
    private bool _loading;
    private bool Physical => TargetMode.SelectedIndex == 1;
    internal bool Pending => _probe != null;
    internal bool Changed { get; private set; }
    internal Func<string,CommunicationServiceProfile> SignalLink = Fy3900Driver.Serial;
    internal Action? ChangedTarget;
    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));

    internal EnvironmentDraft Draft() => new(_project.Digest(), _station, Physical, SignalPort.Text, ScopeHost.Text,
        ScopePort.Text, RunRange.SelectedIndex == 1, [.._chosen], _local);

    internal EnvironmentEditor(VisualProject project, string station, InstrumentTarget? saved,
        Action<InstrumentTarget?> applied, bool allowPhysical = true, EnvironmentDraft? draft = null, bool invalidate = false)
    {
        _project = project;
        _station = station;
        _applied = applied;
        _requirements = new(project);
        InitializeLayout();
        bool match = !invalidate && saved != null && saved.Station == station && saved.Selection.ProjectHash == project.Digest();
        bool useDraft = draft != null && draft.Station == station && draft.ProjectHash == project.Digest();
        if (useDraft)
        {
            _chosen.UnionWith(draft!.Selected);
            _local = draft.Connection;
        }
        else if (match)
        {
            _local = saved!.Selection.Local as LocalInstruments;
            foreach (var item in _requirements.Assess(new Dictionary<string,string>()))
                if (!saved.Selection.Omitted.ContainsKey(item.Id)) _chosen.Add(item.Id);
        }
        Changed = draft != null || saved != null && !match;
        bool generator = _requirements.Devices.Any(d => d.Steps.Length != 0 && d.Role.Driver.Domain == SignalDomains.Generator);
        bool recorder = _requirements.Devices.Any(d => d.Steps.Length != 0 && d.Role.Driver.Domain == SignalDomains.Recorder);
        allowPhysical &= generator || recorder;
        SignalPort.IsEnabled = generator;
        ScopeHost.IsEnabled = ScopePort.IsEnabled = recorder;
        TargetMode.Items = allowPhysical ? ["模拟设备","本机仪器"] : ["模拟设备"];
        TargetMode.IsEnabled = allowPhysical;
        TargetMode.SelectedIndex = allowPhysical && (draft?.Physical ?? saved?.Live) == true ? 1 : 0;
        RunRange.Items = ["整套测试","选择测试项"];
        RunRange.SelectedIndex = (useDraft ? draft!.Partial : match && saved!.Selection.Partial) ? 1 : 0;
        SignalPort.Text = generator ? draft?.Serial ?? saved?.Serial ?? "" : "";
        ScopeHost.Text = recorder ? draft?.Host ?? saved?.Host ?? "" : "";
        ScopePort.Text = draft?.Port ?? saved?.Port ?? "5025";
        TargetMode.SelectionChanged += (_,_) => InvalidateProbe();
        RunRange.SelectionChanged += (_,_) => { if (!_loading) { MarkChanged(); Render(); } };
        foreach (var field in new[] {SignalPort,ScopeHost,ScopePort})
            field.Observe(TextBox.TextProperty, _ => InvalidateProbe());
        ProbeDevices.Click += (_,_) => Probe();
        UseTarget.Click += (_,_) => Apply();
        Render();
    }

    private void MarkChanged()
    {
        Changed = true;
        ChangedTarget?.Invoke();
    }

    internal void Cancel()
    {
        if (_probe is { } previous) { previous.Cancel(); previous.Dispose(); }
        _probe = null;
    }

    private void InvalidateProbe()
    {
        Cancel();
        MarkChanged();
        _local = null;
        Render();
    }

    internal void Connect(string serial,string host,string port)
    {
        if (!TargetMode.IsEnabled) throw new InvalidDataException("该工程未使用支持本机实测的仪器步骤。");
        TargetMode.SelectedIndex = 1;
        if (SignalPort.IsEnabled) SignalPort.Text = serial;
        if (ScopeHost.IsEnabled) ScopeHost.Text = host;
        ScopePort.Text = port;
        Probe();
    }

    private void Probe()
    {
        Cancel();
        MarkChanged();
        _local = null;
        var operation = _probe = new();
        var token = operation.Token;
        var dispatcher = Application.Current!.Dispatcher;
        var serial = SignalPort.Text.Trim();
        var host = ScopeHost.Text.Trim();
        var port = ScopePort.Text.Trim();
        Render();
        _ = Task.Run(async () =>
        {
            LocalInstruments? target = null;
            string error = "";
            try
            {
                if (serial == "" && host == "") throw new InvalidDataException("请填写至少一个设备地址。");
                var link = serial == "" ? null : SignalLink(serial);
                var scope = host == "" ? null : new ZusScope(host, int.TryParse(port, out int n) ? n : 0);
                target = await LocalInstruments.InspectAsync(link,scope,token);
            }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            dispatcher.TryPost(() =>
            {
                if (_probe != operation) return;
                operation.Dispose();
                _local = target;
                _probe = null;
                Render();
                if (error != "") ProbeStatus.Text = error;
            });
        });
    }

    private static TextBlock Note(string text, bool problem = false) => new()
    {
        Text = text, Wrap = true, VerticalAlignment=Alignment.Center,
        Foreground=Color.FromRgb(problem ? 0xA34913u : 0x355569u), FontSize=14
    };

    private Dictionary<string,string> Problems() => !Physical ? [] : _local != null
        ? _local.Problems(_project,_requirements)
        : _requirements.Devices.SelectMany(d => d.Steps).ToDictionary(b => b.Id, _ => "待连接");

    private void Render()
    {
        _loading = true;
        Connections.Visible = Physical;
        ProbeDevices.IsEnabled = !Pending;
        var problems = Problems();
        ProbeStatus.Text = Pending ? "只读检查中…" : _local == null ? "未使用的设备可留空" :
            problems.Count != 0 ? "有设备未就绪，请核对下方提示" :
            _local.Status?.RunMode == "未知" ? "兼容模式 · 无法查询 RUN，请确认正在采集" : "已完成只读检查";
        var roles = new Panel { Spacing=5 }; RoleArea.Child = roles;
        foreach (var role in _requirements.Devices)
        {
            string title = role.Role.Id + "  ·  " + role.Role.Driver.Domain.Title;
            string state = !Physical ? "模拟设备" : _local == null ? "待连接" :
                role.Role.Driver.Domain == SignalDomains.Generator ? _local.Generator :
                role.Role.Driver.Domain == SignalDomains.Recorder ? _local.Recorder : "缺少本机适配";
            if (role.Steps.Length == 0) state = "当前未使用";
            var commands = string.Join("、",role.Steps.Select(b => role.Role.Driver.Domain.Resolve(b.Action).Title).Distinct());
            roles.Add(Row(Note(title + (commands.Length > 0 ? "    " + commands : "")),
                Note(state,role.Steps.Any(b => problems.ContainsKey(b.Id)))));
            // Show the complete connection error once alongside the instrument.
            foreach (var step in role.Steps)
                if (problems.GetValueOrDefault(step.Id) == state) problems[step.Id] = "未就绪";
        }
        foreach (var role in _requirements.Simulated)
            roles.Add(Row(Note(role.Id.StartsWith('#') ? role.Title : role.Id + "  ·  " + role.Title),
                Note(Physical ? "仅支持模拟设备" : "模拟设备", Physical)));
        if (_requirements.Devices.Length == 0 && _requirements.Simulated.Length == 0)
            roles.Add(Note("当前流程未使用设备角色。"));
        var checks = new Panel { Spacing=4 }; ItemArea.Child = checks;
        _checks.Clear();
        var items = _requirements.Assess(problems);
        RunRange.IsEnabled = items.Length > 1;
        foreach (var item in items)
        {
            var check = new CheckBox { Name = "TestItem_" + item.Id, Text = item.Title, Height=32,
                IsEnabled = RunRange.SelectedIndex == 1 && item.Ready,
                IsChecked = RunRange.SelectedIndex == 0 || _chosen.Contains(item.Id) && item.Ready };
            _checks.Add(item.Id,check);
            check.CheckedChanged += (_,_) =>
            {
                if (_loading) return;
                if (check.IsChecked) _chosen.Add(item.Id); else _chosen.Remove(item.Id);
                MarkChanged();
                ValidateSelection();
            };
            string detail = item.Ready ? "可运行" + (item.Roles.Length > 0 ? " · " + string.Join("、",item.Roles) : "") :
                string.Join("，",item.Problems);
            if (item.Dependencies.Length > 0)
                detail += "    依赖 " + string.Join("、",items.Where(i=>item.Dependencies.Contains(i.Id)).Select(i=>i.Title));
            checks.Add(Row(check,Note(detail,!item.Ready)));
        }
        _loading = false;
        ValidateSelection();
        int available = items.Count(item => item.Ready);
        if (Physical && _local != null && RunRange.SelectedIndex == 0 && available < items.Length)
            ScopeSummary.Text = available == 0 ? "当前没有可执行的测试项，请检查设备后重新连接。" :
                $"已有 {available}/{items.Length} 项满足条件。可切换到「选择测试项」单独运行。";
    }

    private static Grid Row(Control first, Control second)
    {
        var grid = new Grid { ColumnSpec = "*,*", ColumnSpacing=12 };
        Grid.SetColumn(second,1);
        grid.Add(first,second);
        return grid;
    }

    private void ValidateSelection()
    {
        _ready = null;
        try
        {
            if (Physical && _local == null) throw new InvalidDataException("请先连接仪器并检查。");
            string[]? selected = RunRange.SelectedIndex == 0 ? null :
                [.._checks.Where(p=>p.Value.IsChecked).Select(p=>p.Key)];
            _ready = _requirements.Select(selected,Problems(), Physical ? _local : null);
            var required = _checks.Where(p => !p.Value.IsChecked && !_ready.Omitted.ContainsKey(p.Key)).Select(p=>p.Value.Text).ToArray();
            ScopeSummary.Text = $"工位 {_station}    已选 {_ready.Coverage}" +
                (required.Length > 0 ? "    自动包含依赖 " + string.Join("、",required) : "") +
                (_ready.Partial ? "    部分运行不判整套合格" : "");
            Feedback.Text = Changed ? "应用后再手动启动" : "当前目标 · " + (Physical ? "本机仪器" : "模拟设备");
        }
        catch (InvalidDataException error)
        {
            ScopeSummary.Text = error.Message;
            Feedback.Text = "当前选择不可运行";
        }
        Safety.Visible = _ready?.Local != null && _requirements.Devices.Any(d=>d.Role.Driver.Domain == SignalDomains.Generator &&
            d.Steps.Any(b=>!_ready.Skipped.Contains(b.Id)));
        UseTarget.IsEnabled = _ready != null && !Pending;
    }

    private void Apply()
    {
        if (_ready == null || Pending) return;
        Changed = false;
        _applied(!Physical && !_ready.Partial ? null :
            new(_ready,_station,SignalPort.Text.Trim(),ScopeHost.Text.Trim(),ScopePort.Text.Trim()));
    }
}
