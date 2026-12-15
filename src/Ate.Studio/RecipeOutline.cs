using Ate.Scripts;

namespace Ate;

internal enum Placement { Before, Into, After }

// A group is a contiguous span. Recurring paths separated by another branch must
// remain distinct so even a hand-written sequence keeps its exact execution order.
internal sealed class RecipeNode(int key, int start, string path, bool group)
{
    public int Key => key;
    public int Start => start;
    public string Path => path;
    public bool Group => group;
    public int End { get; set; } = start + 1;
    public List<RecipeNode> Children { get; } = [];
    public string Title => Group ? Path.Split('/')[^1] : $"#{Start + 1:00}";
    public string ParentPath
    {
        get
        {
            int separator = Path.LastIndexOf('/');
            return !Group ? Path : separator < 0 ? "" : Path[..separator];
        }
    }
}

internal sealed class RecipeOutline
{
    public List<RecipeNode> Roots { get; } = [];
    public Dictionary<int, RecipeNode> Nodes { get; } = [];
    public LabPlan Plan { get; }

    public RecipeOutline(LabPlan plan)
    {
        Plan = plan;
        int groupKey = 0;
        for (int n = 0; n < plan.Sequence.Length; ++n)
        {
            var siblings = Roots;
            string path = "";
            foreach (var part in plan.Sequence[n].Group.Split('/'))
            {
                path = Join(path, part);
                if (siblings.LastOrDefault() is not { Group: true } group || group.Path != path)
                {
                    group = new(--groupKey, n, path, true);
                    Nodes.Add(group.Key, group);
                    siblings.Add(group);
                }
                group.End = n + 1;
                siblings = group.Children;
            }
            RecipeNode step = new(n + 1, n, path, false);
            siblings.Add(step);
            Nodes.Add(step.Key, step);
        }
    }

    private static string Join(string parent, string child) => parent == "" ? child : parent + "/" + child;

    public int[] Steps(IEnumerable<int> keys) => keys.Select(key => Nodes[key])
        .SelectMany(node => Enumerable.Range(node.Start, node.End - node.Start)).Distinct().Order().ToArray();

    public RecipeNode? Neighbor(RecipeNode node, int direction)
    {
        var siblings = Roots;
        while (true)
        {
            int index = siblings.IndexOf(node);
            if (index >= 0) return siblings.ElementAtOrDefault(index + direction);
            siblings = siblings.Single(item => item.Start <= node.Start && item.End >= node.End).Children;
        }
    }

    public (LabPlan Plan, int Index) Move(int sourceKey, int targetKey, Placement placement)
    {
        var source = Nodes[sourceKey];
        var target = Nodes[targetKey];
        if (source == target || (source.Group && source.Start <= target.Start && target.End <= source.End &&
            (target.Path == source.Path || target.Path.StartsWith(source.Path + "/", StringComparison.Ordinal))))
            throw new InvalidDataException("不能拖放到自身或子分组。");
        if (placement == Placement.Into && !target.Group)
            throw new InvalidDataException("只能将项目放入分组。");
        string parent = placement == Placement.Into ? target.Path : target.ParentPath;
        if (parent == "" && !source.Group) throw new InvalidDataException("请将步骤拖到分组内。");
        int at = placement == Placement.Before ? target.Start : target.End;
        var rows = Plan.Sequence.ToList();
        var block = rows.GetRange(source.Start, source.End - source.Start);
        rows.RemoveRange(source.Start, block.Count);
        if (at >= source.End) at -= block.Count;
        rows.InsertRange(at, block.Select(step => step with
        {
            Group = source.Group ? Join(parent, source.Title) + step.Group[source.Path.Length..] : parent
        }));
        var next = Plan with { Sequence = rows.ToArray() };
        next.Validate();
        return (next, at);
    }
}
