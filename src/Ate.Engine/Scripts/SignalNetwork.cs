namespace Ate.Scripts;

public sealed record SignalNode(string Name, string Unit, string Mode = "driver", string Source = "",
    double Value = 0, double Gain = 1, double Offset = 0, double ResponseMs = 0, double Initial = 0,
    string Fault = "", double FaultValue = 0, string FaultStation = "");
public sealed record Cable(string Role, string Net);
public sealed record NodePosition(string Id, float X, float Y);
public sealed record SignalNetwork(SignalNode[] Nodes, Cable[] Cables, double TickMs = 1, NodePosition[]? Layout = null)
{
    public static SignalNetwork Suggest(LabPlan lab)
    {
        var ports = lab.Routes.Select(route => new SignalNode(route.Role, route.Unit,
            lab.Library.Any(i => i.Role == route.Role && i.Command is "set" or "write") ? "drive" : "driver")).ToList();
        if (ports.Exists(p => p.Unit == "V") && !ports.Exists(p => p.Name == "REF"))
            ports.Add(new("REF", "V", "constant", Value: lab.Nominal));
        return new(ports.ToArray(), lab.Routes.Select(r => new Cable(r.Role, r.Role)).ToArray());
    }

    public SignalNetwork ChangeRoute(Route? previous, Route? current)
    {
        if (previous == null && current != null)
        {
            var port = Nodes.SingleOrDefault(n => n.Name == current.Role);
            if (port != null && port.Unit != current.Unit)
                throw new InvalidDataException($"同名网络 {port.Name} 的单位不匹配。");
            return this with
            {
                Nodes = port == null ? [.. Nodes, new(current.Role, current.Unit)] : Nodes,
                Cables = [.. Cables, new(current.Role, current.Role)]
            };
        }
        if (previous == null) throw new InvalidDataException("未指定原有仪器。");
        string original = "device:" + previous.Role;
        return this with
        {
            Cables = current == null ? Cables.Where(c => c.Role != previous.Role).ToArray() :
                Cables.Select(c => c.Role == previous.Role ? c with { Role = current.Role } : c).ToArray(),
            Layout = current == null ? Layout?.Where(p => p.Id != original).ToArray() :
                Layout?.Select(p => p.Id == original ? p with { Id = "device:" + current.Role } : p).ToArray()
        };
    }

    public SignalNetwork Rewire(string role, string signal) => this with
    {
        Cables = Cables.Select(wire => wire.Role == role ? wire with { Net = signal } : wire).ToArray()
    };

    internal SignalNode[] Validate(Route[] routes)
    {
        if (Nodes is not { Length: <= 32 } || Cables is not { Length: <= 16 } ||
            !double.IsFinite(TickMs) || TickMs is <= 0 or > 60000)
            throw new InvalidDataException("lab.json 信号网络容量或时间步无效。");
        var nets = new Dictionary<string, SignalNode>();
        foreach (var node in Nodes)
        {
            if (node == null || !LabPlan.Name(node.Name) || !nets.TryAdd(node.Name, node) || !LabPlan.Unit(node.Unit))
                throw new InvalidDataException($"lab.json 网络名称重复或单位错误 {node?.Name}。");
            if (node.Mode is not ("driver" or "drive" or "constant" or "link") ||
                (node.Mode == "link" ? !LabPlan.Name(node.Source) : node.Source != "") ||
                node.Fault is not ("" or "open" or "stuck" or "offset") ||
                (node.FaultStation != "" && !StationProfile.ValidId(node.FaultStation)) ||
                node.ResponseMs is < 0 or > 3600000 ||
                !new[] { node.Value, node.Gain, node.Offset, node.Initial, node.ResponseMs, node.FaultValue }.All(double.IsFinite))
                throw new InvalidDataException($"lab.json 网络 {node.Name} 的来源、动态参数或故障无效。");
        }
        var wired = new HashSet<string>();
        var driven = new HashSet<string>();
        foreach (var cable in Cables)
        {
            if (cable == null || routes.FirstOrDefault(r => r.Role == cable.Role) is not { } route || !wired.Add(cable.Role))
                throw new InvalidDataException($"lab.json 仪器不存在或重复接线 {cable?.Role}。");
            if (cable.Net == null || !nets.TryGetValue(cable.Net, out var port))
                throw new InvalidDataException($"lab.json {route.Role} 接线端口不存在 {cable.Net}。");
            if (port.Unit != route.Unit)
                throw new InvalidDataException($"lab.json {route.Role} ({route.Unit}) 与 {port.Name} ({port.Unit}) 单位冲突。");
            if (port.Mode == "drive" && !driven.Add(port.Name))
                throw new InvalidDataException($"lab.json 网络 {port.Name} 有重复驱动。");
        }
        foreach (var route in routes)
            if (!wired.Contains(route.Role)) throw new InvalidDataException($"lab.json {route.Role} 缺少接线。");
        var arranged = new HashSet<string>();
        foreach (var item in Layout ?? [])
            if (item == null || (item.Id != "DUT" && !routes.Any(r => item.Id == "device:" + r.Role)) ||
                !arranged.Add(item.Id) || !float.IsFinite(item.X) || !float.IsFinite(item.Y) ||
                Math.Abs(item.X) > 100000 || Math.Abs(item.Y) > 100000)
                throw new InvalidDataException("lab.json 网络节点布局无效。");

        var order = new List<SignalNode>();
        var visiting = new HashSet<string>();
        void Visit(SignalNode node)
        {
            if (order.Contains(node)) return;
            if (!visiting.Add(node.Name)) throw new InvalidDataException($"lab.json 网络循环引用 {node.Name}。");
            if (node.Mode == "link")
            {
                if (!nets.TryGetValue(node.Source, out var source))
                    throw new InvalidDataException($"lab.json 网络 {node.Name} 缺少来源 {node.Source}。");
                if (node.Unit != source.Unit)
                    throw new InvalidDataException($"lab.json 网络 {node.Name} 与 {node.Source} 单位冲突。");
                Visit(source);
            }
            visiting.Remove(node.Name);
            order.Add(node);
        }
        foreach (var node in Nodes) Visit(node);
        return order.ToArray();
    }
}

// A deterministic first-order response per virtual transaction. Instrument waits
// and animation frame rate cannot change the simulated elapsed time.
internal sealed class SignalModel
{
    private readonly SignalNode[] _order;
    private readonly Dictionary<string, string> _cables;
    private readonly Dictionary<string, double> _input = [], _output = [];
    private readonly HashSet<string> _open = [];
    private readonly string _station;
    private readonly double _tick;

    public SignalModel(SignalNetwork network, Route[] routes, string station)
    {
        _order = network.Validate(routes);
        _cables = network.Cables.ToDictionary(c => c.Role, c => c.Net);
        _station = station;
        _tick = network.TickMs;
        foreach (var port in _order) _input[port.Name] = _output[port.Name] = port.Initial;
    }

    public double Exchange(string role, double raw, double[]? samples)
    {
        if (!_cables.TryGetValue(role, out var net)) throw new InvalidDataException($"仪器 {role} 未接线。");
        _input[net] = raw;
        _open.Clear();
        SignalNode? selected = null;
        foreach (var port in _order)
        {
            if (net == port.Name) selected = port;
            bool fault = port.FaultStation == "" || port.FaultStation == _station;
            if (fault && port.Fault == "open" || port.Mode == "link" && _open.Contains(port.Source))
            {
                _open.Add(port.Name);
                continue;
            }
            double target = port.Mode switch
            {
                "constant" => port.Value, "link" => _output[port.Source], _ => _input[port.Name]
            };
            target = target * port.Gain + port.Offset;
            if (fault && port.Fault == "offset") target += port.FaultValue;
            double last = _output[port.Name];
            double value = port.ResponseMs == 0 ? target :
                target + (last - target) * Math.Exp(-_tick / port.ResponseMs);
            if (fault && port.Fault == "stuck") value = port.FaultValue;
            if (!double.IsFinite(value)) throw new InvalidDataException($"网络 {port.Name} 响应超出有限范围。");
            _output[port.Name] = value;
        }
        if (_open.Contains(net)) throw new InvalidDataException($"网络 {net} 模拟开路，工位 {_station}。");
        double reading = _output[net];
        if (samples != null && selected is { } signal)
        {
            bool stuck = signal.Fault == "stuck" && (signal.FaultStation == "" || signal.FaultStation == _station);
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = signal.Mode == "driver" && !stuck ? reading + (samples[i] - raw) * signal.Gain : reading;
                if (!double.IsFinite(samples[i])) throw new InvalidDataException($"网络 {net} 采样超出有限范围。");
            }
        }
        return reading;
    }
}
