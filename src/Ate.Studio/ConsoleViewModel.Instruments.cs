using System.Globalization;
using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed record InstrumentRow(int Id, string Role, string Driver, string Channel, string Resource,
    string Unit, string State, string Reading)
{
    public SimpleSharp.Gui.Color StatusInk => State switch
    {
        "已连接" or "已绑定" => StudioUi.Good,
        "未连接" => StudioUi.Muted,
        "操作中" => StudioUi.Accent,
        _ => StudioUi.Danger
    };
}

public sealed partial class ConsoleViewModel
{
    private ManualBench? _manual;
    private readonly Dictionary<string, InstrumentViewModel> _panels = [];
    internal event Action<InstrumentViewModel>? PanelRequested;
    [Observable] private int _instrumentId = 1;
    [Observable] private bool _configuringInstrument;
    [Observable] private string _instrumentRole = "";
    [Observable] private string _instrumentDriver = "";
    [Observable] private string _instrumentChannel = "";
    [Observable] private string _instrumentResource = "";
    [Observable] private string _instrumentUnit = "";
    private string? _instrumentSource;
    private int _configuringId;
    [Observable] private bool _manualConnected;
    [Observable] private string _instrumentSummary = "";
    [Observable] private string _manualStatus = "选择仪器并连接仿真台架。";
    public InstrumentRow[] Instruments { get; private set; } = [];

    [Command] private void ConfigureInstrument() => StudioAction(() =>
    {
        if (ManualConnected) throw new InvalidOperationException("请先断开台架。");
        var plan = CurrentLab();
        _configuringId = InstrumentId;
        _instrumentSource = _scripts!.Lab;
        var route = plan.Routes.ElementAtOrDefault(InstrumentId - 1);
        InstrumentRole = route?.Role ?? "meter";
        InstrumentDriver = route?.Driver ?? "measure";
        InstrumentChannel = route?.Channel ?? "OUT";
        InstrumentResource = route?.Resource ?? "DMM-{station}";
        InstrumentUnit = route?.Unit ?? "V";
        ConfiguringInstrument = true;
    });

    [Command] private void CloseInstrumentSetup() => ConfiguringInstrument = false;
    [Command] private void AddInstrument() => EditInstrument("add");
    [Command] private void ApplyInstrument() => EditInstrument("update");
    [Command] private void RemoveInstrument() => EditInstrument("remove");

    private void EditInstrument(string operation) => StudioAction(() =>
    {
        if (_instrumentSource != _scripts!.Lab || ManualConnected)
            throw new InvalidOperationException("台架已更改，请重新进入配置。");
        var lab = CurrentLab();
        var routes = lab.Routes.ToList();
        var route = new Route(InstrumentRole.Trim(), InstrumentDriver.Trim(), InstrumentChannel.Trim(),
            InstrumentResource.Trim(), InstrumentUnit.Trim());
        int index = _configuringId - 1;
        if (ManagedProject)
        {
            if (operation != "update" || index < 0 || index >= routes.Count)
                throw new InvalidDataException("DC/1 仅允许更改已有三台虚拟仪器的角色、通道或资源。");
            var previous = routes[index];
            routes[index] = route;
            var draft = lab with
            {
                Routes = routes.ToArray(),
                Library = lab.Library.Select(item => item.Role == previous.Role ? item with { Role = route.Role } : item).ToArray()
            };
            draft.Validate();
            _ = ManagedContract.Bind(draft);
            ApplyLabDraft(draft, "已更新 DC/1 角色绑定与设备 SDK，请检查并重新编译。");
            ConfiguringInstrument = false;
            return;
        }
        if (operation == "add") { index = routes.Count; routes.Add(route); }
        else if (index < 0 || index >= routes.Count) throw new InvalidDataException("请选择仪器。");
        else if (operation == "remove") routes.RemoveAt(index);
        else routes[index] = route;
        var graph = lab.Network?.ChangeRoute(operation == "add" ? null : lab.Routes[index],
            operation == "remove" ? null : route);
        ApplyLabDraft(lab with { Routes = routes.ToArray(), Network = graph }, "已更新虚拟仪器配置，连接或检查时验证驱动入口。");
        InstrumentId = Math.Min(index + 1, routes.Count);
        ConfiguringInstrument = false;
    });

    [Command] private void ShowInstruments() => OpenManager();
    internal void OpenManager() => DockRequested?.Invoke("@instruments");
    [Command] private void ConnectInstruments() => ManualOperation("connect");
    [Command] private void DisconnectInstruments() => ManualOperation("close");
    [Command] private void ResetInstruments() => ManualOperation("reset");
    [Command] private void OpenInstrumentPanel() => StudioAction(() =>
    {
        if (ManagedProject) { EditScript(0); return; }
        var selected = Instruments.FirstOrDefault(i => i.Id == InstrumentId) ?? throw new InvalidOperationException("请选择仪器。");
        var plan = _manual?.Plan ?? CurrentLab();
        if (!_panels.TryGetValue(selected.Role, out var panel))
        {
            var route = plan.Routes.Single(r => r.Role == selected.Role);
            _panels[route.Role] = panel = new(this, route, plan);
        }
        UpdateInstruments();
        PanelRequested?.Invoke(panel);
    });

    private void UpdateInstruments()
    {
        if (_scripts == null) return;
        LabPlan? plan = _manual?.Plan;
        if (plan == null && _scripts.Lab != null)
        {
            try { plan = CurrentLab(); }
            catch (InvalidDataException) { }
        }
        string station = _manual?.Station ?? _stations[_scriptStation].Id;
        bool stale = _manual != null && _manual.Project != _scripts;
        string Status(string role) => ManagedProject ? "已绑定" : _manual == null ? "未连接" : stale ? "需重连" :
            _manual.Faulted ? "驱动错误" : _manual.IsDisconnected(role) ? "模拟断线" : Busy ? "操作中" : "已连接";
        string Address(Route r) => r.Resource.Replace("{station}", station);
        foreach (var panel in _panels.Values)
        {
            var route = plan?.Routes.FirstOrDefault(r => r.Role == panel.Role);
            panel.State = route == null ? "无此角色" : Status(panel.Role);
            panel.Address = route == null ? "当前工程未绑定此仪器" :
                $"{station}    /    {route.Driver}    /    {route.Channel}    /    {Address(route)}";
            panel.CanRead = !Busy && route != null && !stale && _manual is { Faulted: false } && !_manual.IsDisconnected(panel.Role);
            panel.CanReset = !Busy && !stale && _manual != null;
        }
        Instruments = (plan?.Routes ?? []).Select((r, i) => new InstrumentRow(i + 1, r.Role, r.Driver, r.Channel,
            Address(r), r.Unit, Status(r.Role), ManagedProject ? "—" : _panels.GetValueOrDefault(r.Role)?.Reading ?? "—")).ToArray();
        OnPropertyChanged(nameof(Instruments));
        InstrumentSummary = ManagedProject ? $"工位 {station}    ·    DC/1    ·    {Instruments.Length} 台" :
            $"工位 {station}    ·    {Instruments.Length} 台    ·    {Instruments.Count(r => r.State=="已连接")} 已连接";
        InstrumentId = Math.Clamp(InstrumentId, Instruments.Length == 0 ? 0 : 1, Instruments.Length);
        if (stale) ManualStatus = "工程已更改，请断开并重新连接以载入最新驱动。";
    }

    internal void ManualOperation(string action, InstrumentViewModel? panel = null)
    {
        if (Busy || !StudioOpen || !Engineer || _scripts == null || SequenceOpen) return;
        if (ManagedProject)
        {
            ManualStatus = ScriptStatus = "C# 设备由仿真过程控制。请在 Meter.cs 设置断点并启动调试。";
            return;
        }
        var source = _scripts;
        var station = _stations[_scriptStation].Id;
        if (action != "close" && _manual != null && _manual.Project != source)
        {
            ManualStatus = "工程已更改，请先断开手动连接。";
            return;
        }
        var command = panel?.Operation.Trim() ?? "";
        var parameter = panel?.Parameter ?? "";
        Busy = CanStop = true;
        UpdateInstruments();
        ManualStatus = "正在操作仿真台架…";
        _cancel = new();
        var token = _cancel.Token;
        Pending = Task.Run(() =>
        {
            string message;
            WorkerReply? reading = null;
            bool cleared = false;
            try
            {
                switch (action)
                {
                    case "connect" when _manual == null:
                        _manual = new(source, station, token);
                        message = $"工位 {station} 已连接，断开后可执行自动测试。";
                        cleared = true;
                        break;
                    case "close":
                        _manual?.Dispose();
                        _manual = null;
                        message = "手动连接已释放。";
                        cleared = true;
                        break;
                    case "reset" when _manual != null:
                        _manual.Reset(token);
                        message = "已复位全部虚拟设备及 DUT 状态。";
                        cleared = true;
                        break;
                    case "read" when _manual != null && panel != null:
                        if (!double.TryParse(parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                            throw new InvalidDataException("请输入有效参数。");
                        reading = _manual.Read(panel.Role, command, value, token);
                        message = $"{panel.Role} 读取完成，手动操作不计入测试批次。";
                        break;
                    case "fault" when _manual != null && panel != null:
                        _manual.InjectDisconnect(panel.Role);
                        message = $"{panel.Role} 模拟断线，请复位台架。";
                        break;
                    default: throw new InvalidOperationException("请先确认连接状态。");
                }
            }
            catch (Exception e) { message = token.IsCancellationRequested ? "手动操作已取消。" : e.Message; }
            _dispatcher.TryPost(() =>
            {
                if (cleared || _manual?.Faulted == true)
                    foreach (var view in _panels.Values) view.Clear(message);
                if (panel != null)
                {
                    if (reading == null) panel.Clear(message);
                    else panel.Result(reading, _manual!.Plan.Routes.Single(r => r.Role == panel.Role).Unit);
                }
                ManualStatus = ScriptStatus = message;
                ManualConnected = _manual != null;
                CanStop = Busy = false;
                _cancel?.Dispose();
                _cancel = null;
                UpdateInstruments();
            });
        });
    }
}
