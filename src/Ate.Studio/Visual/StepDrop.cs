using Ate.Visual;
using SimpleSharp.Gui;

namespace Ate;

public sealed partial class VisualDesk
{
    // Move the entire preorder range. An immediate successor must be a sibling.
    private VisualProject Placed(string id, string target, bool inside, bool before, Block? addition)
    {
        var nodes = Project.Blocks.ToList();
        if (addition != null) nodes.Add(addition);
        int from = nodes.FindIndex(b => b.Id == id);
        var range = nodes.GetRange(from, SubtreeEnd(nodes, from) - from);
        nodes.RemoveRange(from, range.Count);
        int to = nodes.FindIndex(b => b.Id == target);
        if (to < 0) throw new InvalidDataException("不能移入自身或后代步骤");
        var anchor = nodes[to];
        if (inside && !anchor.Container) throw new InvalidDataException("目标不是容器");
        range[0] = range[0] with { Parent = inside ? target : anchor.Parent };
        nodes.InsertRange(inside ? to + 1 : before ? to : SubtreeEnd(nodes, to), range);
        return (Project with { Blocks = [..nodes] }).WithSchema();
    }

    private void MoveStep(string id, string target, bool inside, bool before = false, Block? addition = null)
    {
        var next = Placed(id, target, inside, before, addition);
        if (Project.Blocks.SequenceEqual(next.Blocks)) return;
        next.Validate();
        if (inside) _collapsed.Remove(target);
        Edit(next, id);
    }

    private void DropAt(string? source, PaletteEntry kind, Block target, Rect area, Point point, bool commit)
    {
        float y = (point.Y - area.Y) / area.Height;
        bool inside = target.Container && y is >= .23f and <= .77f;
        bool before = y < .5f;
        var addition = source == null ? NewTool(kind) : null;
        string id = source ?? addition!.Id;
        if (commit)
        {
            Guard(() => MoveStep(id, target.Id, inside, before, addition));
            return;
        }
        try
        {
            Placed(id, target.Id, inside, before, addition).Validate();
            string place = inside ? "内部" : before ? "之前" : "之后";
            Status = $"松开以{(addition == null ? "移动" : "添加")}到“{target.Title}”{place}";
        }
        catch (InvalidDataException error) { Status = "禁止放置    " + error.Message; }
    }
}
