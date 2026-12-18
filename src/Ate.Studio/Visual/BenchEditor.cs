using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private void Bench(Panel tools, ScrollViewer board, Panel props)
    {
        board.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        string[] ports = ["VIN", "LOAD", "VOUT", "GND"];
        Color Accent(string port) => Color.FromRgb(port switch
        {
            "VIN" => 0xB54923u, "LOAD" => 0x7645B4u, "VOUT" => 0x047956u, _ => 0x46586Cu
        });
        var labels = new Dictionary<string, string>
        {
            ["VIN"] = "VIN  输入", ["LOAD"] = "LOAD  负载", ["VOUT"] = "VOUT  输出", ["GND"] = "GND  地"
        };
        var nodes = new List<NodeGraphNode> { new("dut", Project.Model, new(20, 100),
            ports.Select(port => new NodeGraphPort(port, labels[port], true) { AccentColor = Accent(port) }).ToArray()) { IsPositionFixed = true } };
        var edges = new List<NodeGraphEdge>();
        void Wire(Instrument d, string port)
        {
            var next = d with { Port = port };
            SimDriver.CheckPort(next, false);
            Edit(Project with { Devices = Project.Devices.Select(i => i == d ? next : i).ToArray() });
        }
        tools.Add(Row("工位与仪器", () => Guard(ConfigureStations)), Section("接线诊断"));
        foreach (var group in Project.Devices.Where(d => d.Kind != "电压表" && d.Port != "").GroupBy(d => d.Port))
            if (group.Count() > 1) tools.Add(Section($"请复核 {group.Key} 多路连接    " + string.Join("、", group.Select(d => d.Id))));
        foreach (var d in Project.Devices)
        {
            string id = "device:" + d.Id;
            nodes.Add(new(id, d.Id, d.X == 0 && d.Y == 0 ? new(370, (nodes.Count - 1) * 116) : new(d.X, d.Y),
                [new("channel", d.Channel + (d.Port == "" ? "  未接" : "  " + d.Port), false)
                    { AccentColor = Accent(d.Port) }]) { AccentColor = d.Port == "" ? Color.FromRgb(0xB3271C) : Accent(d.Port) });
            if (d.Port != "")
            {
                edges.Add(new(id, new("dut", d.Port), new(id, "channel")));
            }
        }
        var graph = Diagram(new(nodes, edges), moves => Guard(() => Edit(Project with
        {
            Devices = Project.Devices.Select(d => moves.TryGetValue("device:" + d.Id, out var p)
                ? d with { X = (int)p.X, Y = (int)p.Y } : d).ToArray()
        })));
        foreach (var d in Project.Devices.OrderBy(d => d.Port != ""))
            tools.Add(Row(d.Id + (d.Port == "" ? "    未接线" : "    " + d.Port),
                () => graph.Reveal("device:" + d.Id)));
        if (Project.Devices.Length == 0) tools.Add(Section("先在仪器页添加设备"));
        tools.Add(Row("适应窗口", graph.Fit));
        var monitor = new Border();
        props.Add(monitor);
        graph.Observe(NodeGraph.SelectedNodeIdProperty, e =>
        {
            monitor.Child = null;
            if (Project.Devices.FirstOrDefault(d => "device:" + d.Id == e.NewValue) is not { } d) return;
            var info = new Panel { Spacing = 5 };
            monitor.Child = info;
            info.Add(Section(d.Id + "    " + d.Channel), Section("资源    " + d.Resource),
                Section("命令    " + d.Command), Section(d.Port == "" ? "未接线" : labels[d.Port]),
                Row("编辑仪器", () => Guard(() => { _instrument = d.Id; Page = "仪器"; Refresh(); })));
            if (d.Port != "") info.Add(Row("断开 " + d.Port, () => Guard(() => Wire(d, ""))));
        });
        graph.ValidateConnection = (from, to) =>
        {
            var device = Project.Devices.Single(d => "device:" + d.Id == to.NodeId);
            try { SimDriver.CheckPort(device with { Port = from.PortId }, true); return null; }
            catch (InvalidDataException) { return $"{device.Id} 的 {device.Channel} 无法连接 {from.PortId}"; }
        };
        graph.ConnectionRejected += (_, reason) => Status = reason;
        graph.DisconnectRequested += (_, e) => Guard(() =>
            Wire(Project.Devices.Single(d => "device:" + d.Id == e.Edge.To.NodeId), ""));
        graph.ConnectionRequested += (_, e) => Guard(() =>
        {
            var (a, b) = e.From.NodeId == "dut" ? (e.From, e.To) : (e.To, e.From);
            Wire(Project.Devices.Single(d => "device:" + d.Id == b.NodeId), a.PortId);
        });
        board.Content = graph;
        var model = Field(props, "产品型号", Project.Model);
        var nominal = Field(props, "标称电压 (V)", N(Project.Nominal));
        var resistance = Field(props, "输出电阻 (Ω)", N(Project.Resistance));
        string[] stations = ["无", ..StationIds];
        var fault = Options(props, "附加 0.15 Ω 的工位", stations, Project.FaultStation);
        props.Add(Key("应用模型", () => Guard(() => Edit(Project with
        {
            Model = model.Text.Trim(), Nominal = Number(nominal), Resistance = Number(resistance),
            FaultStation = fault.SelectedIndex == 0 ? "" : stations[fault.SelectedIndex]
        }))));
        Status = "在仪器页添加设备，拖动端口连接。电源接 VIN，负载接 LOAD，电压表接 VIN、VOUT 或 GND。";
    }
}
