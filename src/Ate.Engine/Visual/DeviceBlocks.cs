using Ate.Scripts;

namespace Ate.Visual;

/// <summary>A marked top-level group acquires its short-lived devices together and hands them
/// back before the next sibling. Existing item groups keep their ordinary control-flow semantics.</summary>
public static class DeviceBlocks
{
    public static string DeviceRanges(this ItemMethod method)
    {
        var membership=Membership(method);
        return string.Join("\n",method.Body.Where(p=>p.DeviceScope).Select(p=>
        {
            var children=method.Body.Where(c=>!c.DeviceScope && membership.GetValueOrDefault(c.Node.Id)==p.Node.Id).ToArray();
            return $"{p.Node.Id} {children.First().Node.Id} {children.Last().Node.Id}";
        }));
    }

    public static ItemMethod ArrangeDevices(this ItemMethod method,string ranges)
    {
        if (ranges.Length>4096 || method.Library!=null) throw new InvalidDataException("范围过长或测试项已锁定。");
        var result=method;
        foreach(var block in method.Body.Where(p=>p.DeviceScope))
            result=result.UnwrapDevices(block.Node.Id);
        foreach(var line in ranges.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
        {
            if (line.Split(' ',StringSplitOptions.RemoveEmptyEntries) is not [var id,var first,var last])
                throw new InvalidDataException("每行填写占用块编号、首步编号、末步编号，用空格分隔。");
            result=result.WrapDevices(first,last,id);
        }
        return result;
    }

    public static ItemMethod WrapDevices(this ItemMethod method, string first, string last, string id)
    {
        var body = method.Body;
        int start = Array.FindIndex(body, s => s.Node.Id == first);
        int end = Array.FindIndex(body, s => s.Node.Id == last);
        if (method.Library != null || !Formula.Identifier(id) || body.Any(p => p.Node.Id == id) ||
            start < 0 || end < start || body[start].Node.Parent != "" ||
            end + 1 < body.Length && body[end+1].Node.Parent != "" || body[start..(end+1)].Any(p=>p.DeviceScope))
            throw new InvalidDataException("请选择完整的连续顶层步骤，设备占用块不能嵌套。");
        var wrapped = body[start..(end+1)].Select(p => p.Node.Parent == ""
            ? p with { Node = p.Node with { Parent = id } } : p);
        return method with { Body = [..body[..start],
            new ProgramStep(new(id,BlockKind.Group,"使用设备")) { DeviceScope=true },
            ..wrapped, ..body[(end+1)..]] };
    }

    public static ItemMethod UnwrapDevices(this ItemMethod method, string id)
    {
        if (method.Library != null || !method.Body.Any(p=>p.Node.Id==id && p.DeviceScope))
            throw new InvalidDataException("请选择本地设备占用块。");
        return method with { Body = [..method.Body.Where(p=>p.Node.Id!=id).Select(p=>p.Node.Parent==id
            ? p with {Node=p.Node with {Parent=""}} : p)] };
    }

    internal static Dictionary<string,string> Membership(ItemMethod method)
    {
        var inside = new Dictionary<string,string>();
        string current = "";
        foreach (var step in method.Body)
        {
            var node = step?.Node ?? throw new InvalidDataException("测试项步骤缺失。");
            if (node.Parent=="") current = "";
            if (step!.DeviceScope)
            {
                if (node != new Block(node.Id,BlockKind.Group,"使用设备") || step != new ProgramStep(node) {DeviceScope=true} ||
                    !Formula.Identifier(node.Id))
                    throw new InvalidDataException("设备占用块必须是已启用的顶层分组。");
                current = node.Id;
            }
            if (current!="")
            {
                if (node.Id==null || !inside.TryAdd(node.Id,current) ||
                    node.Parent!="" && inside.GetValueOrDefault(node.Parent)!=current)
                    throw new InvalidDataException("设备占用块中的父级或编号无效。");
            }
        }
        return inside;
    }
}
