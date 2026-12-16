using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void Bench(Panel tools, ScrollViewer board, Panel props)
    {
        board.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        string[] ports = ["VIN", "LOAD", "VOUT", "GND"];
        var nodes = new List<NodeGraphNode> { new("dut", Project.Model, new(20, 100),
            ports.Select(port => new NodeGraphPort(port, port, true)).ToArray()) };
        var edges = new List<NodeGraphEdge>();
        void Wire(Instrument d, string port)
        {
            var next = d with { Port = port };
            SimDriver.CheckPort(next, false);
            Edit(Project with { Devices = Project.Devices.Select(i => i == d ? next : i).ToArray() });
        }
        tools.Add(Section("单击断开接线"));
        foreach (var d in Project.Devices)
        {
            string id = "device:" + d.Id;
            nodes.Add(new(id, d.Id, d.X == 0 && d.Y == 0 ? new(370, (nodes.Count - 1) * 116) : new(d.X, d.Y),
                [new("channel", d.Channel, false)]));
            if (d.Port != "")
            {
                edges.Add(new(id, new("dut", d.Port), new(id, "channel")));
                tools.Add(Row(d.Id + "  ×  " + d.Port, () => Guard(() => Wire(d, ""))));
            }
        }
        var graph = Diagram(new(nodes, edges), moves => Guard(() => Edit(Project with
        {
            Devices = Project.Devices.Select(d => moves.TryGetValue("device:" + d.Id, out var p)
                ? d with { X = (int)p.X, Y = (int)p.Y } : d).ToArray()
        })));
        graph.ConnectionRequested += (_, e) => Guard(() =>
        {
            var (a, b) = e.From.NodeId == "dut" ? (e.From, e.To) : (e.To, e.From);
            Wire(Project.Devices.Single(d => "device:" + d.Id == b.NodeId), a.PortId);
        });
        board.Content = graph;
        var model = Field(props, "产品型号", Project.Model);
        var nominal = Field(props, "标称电压 (V)", N(Project.Nominal));
        var resistance = Field(props, "输出电阻 (Ω)", N(Project.Resistance));
        string[] stations = ["无", "A", "B", "C", "D"];
        var fault = Options(props, "附加 0.15 Ω 的工位", stations, Project.FaultStation);
        props.Add(Key("应用模型", () => Guard(() => Edit(Project with
        {
            Model = model.Text.Trim(), Nominal = Number(nominal), Resistance = Number(resistance),
            FaultStation = fault.SelectedIndex == 0 ? "" : stations[fault.SelectedIndex]
        }))));
        Status = "在仪器页添加设备，拖动端口连接。电源接 VIN，负载接 LOAD，电压表接 VIN、VOUT 或 GND。";
    }
}
