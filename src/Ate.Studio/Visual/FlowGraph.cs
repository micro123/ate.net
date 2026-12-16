using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    // Move the entire preorder range. An immediate successor must be a sibling.
    internal void MoveStep(string id, string target, bool inside, bool before = false, Block? addition = null)
    {
        var nodes = Project.Blocks.ToList();
        if (addition != null) nodes.Add(addition);
        int End(int start)
        {
            var ids = new HashSet<string> { nodes[start].Id };
            int i = start + 1;
            while (i < nodes.Count && ids.Contains(nodes[i].Parent)) ids.Add(nodes[i++].Id);
            return i;
        }
        int from = nodes.FindIndex(b => b.Id == id);
        var range = nodes.GetRange(from, End(from) - from);
        nodes.RemoveRange(from, range.Count);
        int to = nodes.FindIndex(b => b.Id == target);
        if (to < 0) throw new InvalidDataException("不能移入自身或后代步骤");
        var anchor = nodes[to];
        if (inside && !anchor.Container) throw new InvalidDataException("目标不是容器");
        range[0] = range[0] with { Parent = inside ? target : anchor.Parent };
        nodes.InsertRange(inside ? to + 1 : before ? to : End(to), range);
        if (!Project.Blocks.SequenceEqual(nodes)) Edit(Project with { Blocks = [..nodes] }, id);
    }

    private static NodeGraph Diagram(NodeGraphData data, Action<IReadOnlyDictionary<string, Point>> move)
    {
        var graph = new NodeGraph { Data = data, Routing = NodeGraphRouting.AvoidCards };
        graph.FitOnNextLayout();
        graph.MoveRequested += (_, e) => move(new Dictionary<string, Point> { [e.NodeId] = e.Position });
        graph.MoveBatchRequested += (_, e) => move(e.Positions);
        return graph;
    }

    private NodeGraph FlowGraph(Panel tools)
    {
        tools.Add(Row("自动布局", () => Guard(() => Edit(Project with
        {
            Blocks = Project.Blocks.Select(b => b with { X = 0, Y = 0 }).ToArray()
        }))));
        var blocks = Project.Blocks;
        var nodes = new List<NodeGraphNode>();
        var edges = new List<NodeGraphEdge>();
        var last = new Dictionary<string, string>();
        for (int i = 0; i < blocks.Length; i++)
        {
            var b = blocks[i];
            var ports = new List<NodeGraphPort> { new("in", "入口", false) };
            ports.Add(new("next", b.Container ? "出口" : b.Kind == BlockKind.Break ? "跳出" : "下一步", true));
            if (b.Container) ports.Add(new("body", b.Kind switch
            {
                BlockKind.Sweep => "每轮", BlockKind.Group => "子流程", BlockKind.IfFail => "超限", _ => "合格"
            }, true));
            int col = i / 3 % 2 == 0 ? i % 3 : 2 - i % 3;
            var position = b.X == 0 && b.Y == 0 ? new Point(30 + col * 228, 30 + i / 3 * 152) : new Point(b.X, b.Y);
            nodes.Add(new(b.Id, $"{i+1:00}  {b.Title}", position, ports)
            {
                AccentColor = Color.FromRgb(b.Container ? 0x7453AAu : b.Judge ? 0x087B62u : 0x176BBCu)
            });
            if (last.TryGetValue(b.Parent, out string? prior))
                edges.Add(new(b.Id, new(prior, "next"), new(b.Id, "in")));
            else if (b.Parent != "") edges.Add(new(b.Id, new(b.Parent, "body"), new(b.Id, "in")));
            last[b.Parent] = b.Id;
        }
        var graph = Diagram(new(nodes, edges), moves => Guard(() => Edit(Project with
        {
            Blocks = blocks.Select(b => moves.TryGetValue(b.Id, out var p)
                ? b with { X = (int)Math.Round(p.X), Y = (int)Math.Round(p.Y) } : b).ToArray()
        })));
        if (blocks.Any(b => b.Id == Selected)) graph.SelectedNodeId = Selected;
        graph.Observe(NodeGraph.SelectedNodeIdProperty, e =>
        {
            if (blocks.FirstOrDefault(b => b.Id == e.NewValue) is { } b) Inspect(b);
        });
        graph.ConnectionRequested += (_, e) => Guard(() =>
        {
            var (source, dest) = e.From.PortId == "in" ? (e.To, e.From) : (e.From, e.To);
            MoveStep(dest.NodeId, source.NodeId, source.PortId == "body");
        });
        Status = "拖动标题移动节点，连接出口调整顺序，连接每轮或条件端口插入子步骤。";
        return graph;
    }
}
