using System.Globalization;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private string? _networkSource;
    private LabPlan? _diagramPlan;
    private SignalNetwork? _diagram;
    private int _portIndex, _socketIndex;
    public NodeGraphData Signals { get; private set; } = new([], []);
    internal event Action? FitNetwork;
    [Observable] private bool _editingSignal;
    [Observable] private string _netTitle = "无端口";
    [Observable] private string _socket = "无仪器";
    [Observable] private string _signalInfo = "请先添加仪器";
    [Observable] private string _netName = "";
    [Observable] private string _netUnit = "";
    [Observable] private string _netMode = "driver";
    [Observable] private string _netSource = "";
    [Observable] private string _netValue = "0";
    [Observable] private string _netGain = "1";
    [Observable] private string _netOffset = "0";
    [Observable] private string _netTick = "1";
    [Observable] private string _netResponse = "0";
    [Observable] private string _netInitial = "0";
    [Observable] private string _netFault = "none";
    [Observable] private string _netFaultValue = "0";
    [Observable] private string _netStation = "";

    [Command] private void ShowNetwork()
    {
        if (ManagedProject) { ShowManagedSdk(); return; }
        DockRequested?.Invoke("@network");
        FitNetwork?.Invoke();
    }

    private void RefreshNetwork()
    {
        if (_networkSource == _scripts?.Lab) return;
        _networkSource = _scripts?.Lab;
        _diagramPlan = null;
        _diagram = null;
        EditingSignal = false;
        if (ManagedProject)
        {
            SignalInfo = "DC/1 仿真使用电源、负载和万用表的固定连接。";
            Signals = new([], []);
            OnPropertyChanged(nameof(Signals));
            return;
        }
        try
        {
            var lab = CurrentLab();
            var network = lab.Network ?? SignalNetwork.Suggest(lab);
            _diagramPlan = lab;
            _diagram = network;
            Signals = Diagram(lab, network);
            SignalInfo = lab.Network == null ? "当前为建议接线。拖线或应用端口后写入工程草稿。" :
                $"{lab.Product}    /    {network.Cables.Length} 条接线    /    {network.Nodes.Length} 个端口    /    每次推进 {network.TickMs:G} ms";
        }
        catch (InvalidDataException e)
        {
            Signals = new([], []);
            SignalInfo = e.Message;
        }
        OnPropertyChanged(nameof(Signals));
        ReadPort();
    }

    private static NodeGraphData Diagram(LabPlan lab, SignalNetwork network)
    {
        var ports = network.Nodes.Select(n => new NodeGraphPort(n.Name, n.Name + "  " + n.Unit, n.Mode != "drive")
        {
            AccentColor = Color.FromRgb(n.Fault != "" ? 0xB84D13u : n.Mode == "drive" ? 0x007C68u : 0x186AC0u)
        }).ToArray();
        var nodes = new List<NodeGraphNode> { new("DUT", "DUT   " + lab.Product, Point.Zero, ports) };
        var edges = new List<NodeGraphEdge>();
        foreach (var wire in network.Cables)
        {
            var route = lab.Routes.Single(r => r.Role == wire.Role);
            string id = "device:" + route.Role;
            bool drive = !ports.Single(p => p.Id == wire.Net).IsOutput;
            var terminal = new NodeGraphPort(route.Role, route.Channel + "  " + route.Unit, drive);
            nodes.Add(new(id, route.Role, Point.Zero, [terminal]));
            NodeGraphEndpoint port = new("DUT", wire.Net), instrument = new(id, route.Role);
            edges.Add(new(route.Role, drive ? instrument : port, drive ? port : instrument));
        }
        var arranged = new NodeGraphData(nodes, edges).Arrange();
        if (network.Layout == null) return arranged;
        var positions = network.Layout.ToDictionary(p => p.Id);
        return new(arranged.Nodes.Select(node => positions.TryGetValue(node.Id, out var p)
            ? node with { Position = new Point(p.X, p.Y) } : node), edges);
    }

    private void ReadPort()
    {
        static string F(double value) => value.ToString("G", CultureInfo.InvariantCulture);
        _portIndex = Math.Clamp(_portIndex, 0, Math.Max(0, (_diagram?.Nodes.Length ?? 0) - 1));
        _socketIndex = Math.Clamp(_socketIndex, 0, Math.Max(0, (_diagram?.Cables.Length ?? 0) - 1));
        var port = _diagram?.Nodes.ElementAtOrDefault(_portIndex);
        var cable = _diagram?.Cables.ElementAtOrDefault(_socketIndex);
        NetTitle = port == null ? "无端口" : $"DUT / {port.Name}";
        Socket = cable == null ? "无仪器" : cable.Role + " → " + cable.Net;
        SocketRole = cable?.Role ?? "无仪器";
        NetName = port?.Name ?? "";
        NetUnit = port?.Unit ?? "V";
        NetMode = port?.Mode ?? "driver";
        NetSource = port?.Source ?? "";
        NetGain = F(port?.Gain ?? 1);
        NetOffset = F(port?.Offset ?? 0);
        NetInitial = F(port?.Initial ?? 0);
        NetResponse = F(port?.ResponseMs ?? 0);
        NetTick = F(_diagram?.TickMs ?? 1);
        NetValue = F(port?.Value ?? 0);
        NetFault = port?.Fault is { Length: > 0 } fault ? fault : "none";
        NetFaultValue = F(port?.FaultValue ?? 0);
        NetStation = port?.FaultStation ?? "";
    }

    [Command] private void NextPort()
    {
        _portIndex = (_portIndex + 1) % Math.Max(1, _diagram?.Nodes.Length ?? 0);
        ReadPort();
    }
    [Observable] private string _socketRole = "无仪器";
    [Command] private void NextSocket()
    {
        _socketIndex = (_socketIndex + 1) % Math.Max(1, _diagram?.Cables.Length ?? 0);
        ReadPort();
    }
    internal void SelectTerminal(NodeGraphEndpoint? selected)
    {
        if (selected is not { } endpoint || _diagram == null || EditingSignal) return;
        if (endpoint.NodeId == "DUT") _portIndex = Array.FindIndex(_diagram.Nodes, n => n.Name == endpoint.PortId);
        else _socketIndex = Array.FindIndex(_diagram.Cables, w => w.Role == endpoint.PortId);
        ReadPort();
    }

    [Command] private void ConfigureSignal() { ReadPort(); EditingSignal = true; }
    [Command] private void BackToGraph() { ReadPort(); EditingSignal = false; }
    [Command] private void FitDiagram() => FitNetwork?.Invoke();
    [Command] private void NextSignalMode() => NetMode = NetMode switch
    {
        "driver" => "constant", "constant" => "link", "link" => "drive", _ => "driver"
    };
    [Command] private void NextSignalFault() => NetFault = NetFault switch
    {
        "none" => "open", "open" => "stuck", "stuck" => "offset", _ => "none"
    };

    [Command] private void ApplySignal() => EditNetwork(false, false);
    [Command] private void AddSignal() => EditNetwork(true, false);
    [Command] private void DeleteSignal() => EditNetwork(false, true);
    [Command] private void RemoveNetwork() => StudioAction(() =>
    {
        ApplyLabDraft(CurrentLab() with { Network = null }, "已恢复驱动直连。");
        FitNetwork?.Invoke();
    });

    private void EditNetwork(bool add, bool remove) => StudioAction(() =>
    {
        static double N(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        var network = _diagram ?? throw new InvalidOperationException("请先修复台架。");
        var nodes = network.Nodes.ToList();
        int index = _portIndex;
        if (remove) nodes.RemoveAt(index);
        else
        {
            var node = new SignalNode(NetName.Trim(), NetUnit.Trim(), NetMode, NetMode == "link" ? NetSource.Trim() : "",
                N(NetValue), N(NetGain), N(NetOffset), N(NetResponse), N(NetInitial), NetFault == "none" ? "" : NetFault, N(NetFaultValue), NetStation.Trim());
            if (add) { index = nodes.Count; nodes.Add(node); }
            else nodes[index] = node;
        }
        ApplyLabDraft(CurrentLab() with { Network = network with { Nodes = nodes.ToArray(), TickMs = N(NetTick) } },
            "端口及响应参数已写入草稿。");
        EditingSignal = false;
        _portIndex = index;
        ReadPort();
        FitNetwork?.Invoke();
    });

    internal string? ValidateWire(NodeGraphEndpoint from, NodeGraphEndpoint to)
    {
        if (_diagram == null || _diagramPlan == null) return "请先修复台架。";
        if ((from.NodeId == "DUT") == (to.NodeId == "DUT")) return "请连接仪器和 DUT 端口。";
        var role = from.NodeId == "DUT" ? to.PortId : from.PortId;
        var net = from.NodeId == "DUT" ? from.PortId : to.PortId;
        if (!_diagram.Cables.Any(c => c.Role == role)) return "仪器不存在。";
        try { _diagram.Rewire(role, net).Validate(_diagramPlan.Routes); return null; }
        catch (InvalidDataException e) { return e.Message; }
    }

    [Command] private void ConnectSelectedPort() => StudioAction(() =>
    {
        var network = _diagram ?? throw new InvalidDataException("请先配置虚拟仪器。");
        var wire = network.Cables.ElementAtOrDefault(_socketIndex) ?? throw new InvalidDataException("没有仪器。");
        var port = network.Nodes[_portIndex];
        if ((network.Nodes.Single(n => n.Name == wire.Net).Mode == "drive") != (port.Mode == "drive"))
            throw new InvalidDataException("接线方向不一致。");
        Rewire(wire.Role, port.Name);
    });

    private void Rewire(string role, string port)
    {
        var network = _diagram!;
        ApplyLabDraft(CurrentLab() with { Network = network.Rewire(role, port) }, $"接线已更新    {role} → DUT / {port}");
        _socketIndex = Array.FindIndex(network.Cables, c => c.Role == role);
        _portIndex = Array.FindIndex(network.Nodes, n => n.Name == port);
        ReadPort();
    }

    internal void ConnectPort(NodeGraphConnection connection) => StudioAction(() =>
    {
        if (connection.Data != Signals) throw new InvalidDataException("接线已变化，请重试。");
        if (ValidateWire(connection.From, connection.To) is { } reason) throw new InvalidDataException(reason);
        bool fromDut = connection.From.NodeId == "DUT";
        Rewire(fromDut ? connection.To.PortId : connection.From.PortId,
            fromDut ? connection.From.PortId : connection.To.PortId);
    });

    internal void MoveNodes(NodeGraphData data, IReadOnlyDictionary<string, Point> positions) => StudioAction(() =>
    {
        if (data != Signals || _diagram == null) return;
        var layout = data.Nodes.Select(n =>
        {
            var at = positions.GetValueOrDefault(n.Id, n.Position);
            return new NodePosition(n.Id, at.X, at.Y);
        }).ToArray();
        ApplyLabDraft(CurrentLab() with { Network = _diagram with { Layout = layout } }, "接线图布局已写入草稿。");
    });
}
