using SimpleSharp.Gui.Dsl;
using Ate.Visual;
using Ate.Components;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private static NodeGraph Diagram(NodeGraphData data, Action<IReadOnlyDictionary<string, Point>> move)
    {
        var graph = new NodeGraph { Data = data, Routing = NodeGraphRouting.AvoidCards };
        graph.FitOnNextLayout();
        graph.MoveRequested += (_, e) => move(new Dictionary<string, Point> { [e.NodeId] = e.Position });
        graph.MoveBatchRequested += (_, e) => move(e.Positions);
        return graph;
    }

    private static Block Position(Block b, Point p, bool data)
    {
        int Snap(float v) => (int)Math.Round(v / 8) * 8;
        return data ? b with { DataPosition = new(Snap(p.X), Snap(p.Y)) }
            : b with { X = Snap(p.X), Y = Snap(p.Y) };
    }

    private void DropOnGraph(NodeGraph graph, PaletteEntry kind, Point point)
    {
        var view = graph.CaptureViewState();
        var area = graph.WindowBounds;
        if (view.RootCamera is not { } camera) { AddTool(kind); return; }
        var p = new Point(camera.Center.X + (point.X - area.X - area.Width / 2) / camera.Zoom - 72,
                          camera.Center.Y + (point.Y - area.Y - area.Height / 2) / camera.Zoom - 14);
        var block = Position(NewTool(kind), p, Page == "数据流");
        Add(block);
        var current = (NodeGraph)Shell.Find<ScrollViewer>("Board").Content!;
        current.TryRestoreViewState(view with { SelectedNodeId = block.Id, SelectedNodeIds = [block.Id], SelectedEdgeId = null });
    }

    private bool HasInputPort(Block node) => node.Kind switch
    {
        BlockKind.Panel => node.Panel?.Operation == PanelOperation.Enter,
        BlockKind.Device => node.Action is { Result: "" } && node.Settings == null && node.Unit != "" &&
            !Project.DeviceRoles!.Single(r => r.Id == node.Device).Driver.Domain.Resolve(node.Action).WaveSlot,
        _ => Signals.HasInput(node.Kind)
    };

    private NodeGraph FlowGraph(Panel tools, bool data = false)
    {
        var blocks = Project.Blocks;
        var disabled = Project.DisabledSteps();
        var nodes = new List<NodeGraphNode>();
        var edges = new List<NodeGraphEdge>();
        var last = new Dictionary<string, string>();
        var parallel = blocks.Where(b => b.Kind == BlockKind.Parallel).Select(b => b.Id).ToHashSet();
        for (int i = 0; i < blocks.Length; i++)
        {
            var b = blocks[i];
            var ports = new List<NodeGraphPort> { new("in", "入口", false) };
            ports.Add(new("next", b.Container ? "出口" : b.Kind == BlockKind.Break ? "跳出" : b.Kind == BlockKind.Continue ? "跳过" : "下一步", true));
            if (b.Container) ports.Add(new("body", b.Kind switch
            {
                _ when b.Loop => "每轮", BlockKind.Group => "子流程", BlockKind.IfFail => "超限",
                BlockKind.Parallel => "分支", BlockKind.Cleanup => "收尾",
                BlockKind.IfInside => "区间内", BlockKind.IfOutside => "区间外", _ => "合格"
            }, true));
            if (data)
            {
                ports.Clear();
                bool binary = ScalarMath.Binary(b.Kind);
                if (HasInputPort(b)) ports.Add(new("in", Signals.WaveInput(b.Kind) ? "波形" : binary ? "输入 A" : "输入", false));
                if (binary) ports.Add(new("inB", "输入 B", false));
                if (b.Component is { } call)
                {
                    var component = Project.ResolveComponent(call);
                    foreach (var input in component.Inputs.Where(i => i.Default == null))
                        ports.Add(new("pin_" + input.Key,input.Title,false));
                    foreach (var output in component.Outputs)
                        ports.Add(new("port_" + output.Key,output.Title,true));
                }
                if (b.Kind == BlockKind.Group) ports.Add(new("out", "子流程", true));
                if (b.HasOutput)
                    ports.Add(new("out", b.Wave ? "波形" : "数值", true));
            }
            int col = i / 3 % 2 == 0 ? i % 3 : 2 - i % 3;
            var position = new Point(32 + col * 232, 32 + i / 3 * 152);
            if (data && b.DataPosition is { } at) position = new(at.X, at.Y);
            if (!data && (b.X != 0 || b.Y != 0)) position = new(b.X, b.Y);
            nodes.Add(new(b.Id, $"{i+1:00}  {b.Title}", position, ports)
            {
                AccentColor = Color.FromRgb(disabled.Contains(b.Id) ? 0x888888u : b.Container ? 0x7453AAu : b.Judge ? 0x087B62u : 0x176BBCu)
            });
            if (data)
            {
                foreach (var link in b.Component?.Inputs ?? [])
                    if (link.Source != "" && nodes.Any(n => n.Id == link.Source))
                        edges.Add(new(b.Id + ":" + link.Key,new(link.Source,link.Output == "" ? "out" : "port_" + link.Output),
                            new(b.Id,"pin_" + link.Key)));
                if (b.Input != "") edges.Add(new(b.Id, new(b.Input, "out"), new(b.Id, "in")));
                if (b.InputB is { } second) edges.Add(new(b.Id + ":B", new(second, "out"), new(b.Id, "inB")));
                continue;
            }
            if (last.TryGetValue(b.Parent, out string? prior) && !parallel.Contains(b.Parent))
                edges.Add(new(b.Id, new(prior, "next"), new(b.Id, "in")));
            else if (b.Parent != "") edges.Add(new(b.Id, new(b.Parent, "body"), new(b.Id, "in")));
            last[b.Parent] = b.Id;
        }
        void Move(IReadOnlyDictionary<string, Point> moves) => Guard(() => Edit(Project with
        {
            Blocks = Project.Blocks.Select(b => moves.TryGetValue(b.Id, out var p)
                ? Position(b, p, data) : b).ToArray()
        }));
        var diagram = new NodeGraphData(nodes, edges);
        var graph = Diagram(diagram, Move);
        void Arrange() => Move(diagram.Arrange().Nodes.ToDictionary(n => n.Id, n => n.Position));
        graph.ContextMenu = new([
            new MenuAction("自动布局", Arrange),
            new MenuAction("适应窗口", graph.Fit)
        ]);
        var box = new Button { Text = "框选节点", Height = 34, ToolTipText = "也可按住 Shift 从空白处拖动" };
        box.Click += (_, _) =>
        {
            graph.ExtendSelection = !graph.ExtendSelection;
            box.Text = graph.ExtendSelection ? "退出框选" : "框选节点";
            Status = graph.ExtendSelection ? "从空白处拖动框选，退出框选后拖动标题可整体移动" : "拖动任意选中节点的标题移动所选节点";
        };
        tools.Add(Row("自动布局", Arrange), box);
        Block Connect(string id, string port, string source, string output="out")
        {
            var target = Project.Blocks.Single(b => b.Id == id);
            if (target.Component is { } call && port.StartsWith("pin_",StringComparison.Ordinal))
            {
                string key = port[4..];
                var input = Project.ResolveComponent(call).Inputs.Single(i => i.Key == key);
                string name = output.StartsWith("port_",StringComparison.Ordinal) ? output[5..] : "";
                var pins = call.Inputs.Where(i => i.Key != key).ToList();
                if (source != "")
                {
                    if (!ComponentRules.Candidates(Project,target,input).Any(p => p.Instance == source && p.Output == name))
                        throw new InvalidDataException($"{input.Title} 需要上游 {input.Type.Identity} {input.Type.Unit}");
                    pins.Add(new(key,source,name));
                }
                return target with { Component=call with { Inputs=pins.ToArray() } };
            }
            if (output != "out") throw new InvalidDataException("请连接组合节点的命名输入或使用其数值端口");
            return port == "inB"
                ? ScalarMath.Connect(target, target.Input, source == "" ? null : source, Project.Blocks)
                : ScalarMath.Connect(target, source, target.InputB, Project.Blocks);
        }
        graph.ValidateConnection = (source, dest) =>
        {
            try
            {
                if (data)
                {
                    var target = Connect(dest.NodeId, dest.PortId, source.NodeId, source.PortId);
                    if (target.Component != null) return null;
                    return Signals.Candidates(Project, target).Any(b => b.Id == source.NodeId)
                        ? null : "输入必须来自作用域内类型和单位匹配的上游步骤";
                }
                Placed(dest.NodeId, source.NodeId, source.PortId == "body", false, null).Validate();
                return null;
            }
            catch (InvalidDataException error) { return error.Message; }
        };
        graph.ConnectionRejected += (_, reason) => Status = "禁止连线    " + reason;
        if (blocks.Any(b => b.Id == Selected)) graph.SelectedNodeId = Selected;
        graph.Observe(NodeGraph.SelectedNodeIdProperty, e =>
        {
            if (!Busy && e.NewValue != Selected && blocks.FirstOrDefault(b => b.Id == e.NewValue) is { } b)
                SwitchSelection(b, () => graph.SelectedNodeId = Selected);
        });
        graph.ConnectionRequested += (_, e) => Guard(() =>
        {
            var (source, dest) = e.From.PortId is "in" or "inB" || e.From.PortId.StartsWith("pin_",StringComparison.Ordinal) ? (e.To, e.From) : (e.From, e.To);
            if (data)
            {
                ReplaceBlock(Connect(dest.NodeId, dest.PortId, source.NodeId, source.PortId));
                return;
            }
            MoveStep(dest.NodeId, source.NodeId, source.PortId == "body");
        });
        if (data) graph.DisconnectRequested += (_, e) => Guard(() =>
            ReplaceBlock(Connect(e.Edge.To.NodeId, e.Edge.To.PortId, "")));
        Status = data ? "从上游输出连到输入，波形与数值使用不同端口。" : "拖动标题移动节点，连接出口调整顺序，连接每轮或条件端口插入子步骤。";
        return graph;
    }
}
