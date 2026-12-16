using Ate.Components;
using Ate.Outputs;

namespace Ate.Visual;

public sealed record PcsUpgrade(string Before,VisualProject Project,int Items,int Cases,int Captures,int Checks,int Readings)
{
    public string Summary => $"转换 {Items} 个检测步骤，保留 {Cases} 组工况、{Captures} 份记录、{Checks} 条检查证据和 {Readings} 个专项测点";
}

public static class PcsTransfer
{
    public static PcsPlan? InspectionPlan(this VisualProject project) => PcsFiles.Plan(project);

    public static bool IsPcsItem(this Block b) => b.Kind == BlockKind.Inspection ||
        b.Component is { Package:PcsLibrary.Id } c && PcsCatalog.All.Any(i => PcsLibrary.Key(i.Number) == c.Node);

    public static PcsUpgrade Upgrade(this VisualProject source, ComponentLibrary library)
    {
        source.Validate();
        var plan = source.Pcs ?? throw new InvalidDataException("请选择含原检测方案的工程");
        if (library.Id != PcsLibrary.Id || library.Catalog?.Format != PcsLibrary.Format)
            throw new InvalidDataException("请选择 PCS 检测目录组件包");
        var draft = source.Reference(library);
        var project = Freeze(draft,plan);
        project.Validate();
        if (project.Bytes().Length > project.MaximumBytes) throw new InvalidDataException("升级后工程超过容量限制，请分批处理");
        if (!LibraryFile.Encode(plan).AsSpan().SequenceEqual(LibraryFile.Encode(project.InspectionPlan())))
            throw new InvalidDataException("检测方案往返不一致，已保留原工程");
        return new(source.Digest(),project,source.Blocks.Count(b => b.Kind == BlockKind.Inspection),
            plan.Cases.Length,plan.Cases.Count(c => c.Capture != null),plan.Evidence.Length,plan.Measurements?.Length ?? 0);
    }

    // Studio calls this after editing the authoring model. Native blocks are converted at the boundary.
    internal static VisualProject Sync(this VisualProject project)
    {
        if (project.Inspections?.Package != PcsLibrary.Id) return project;
        if (project.Pcs != null) return Freeze(project,project.Pcs);
        if (project.Blocks.Any(b => b.Kind == BlockKind.Inspection ||
            b.Component?.Package == PcsLibrary.Id && b.Component.Inputs.Length == 0))
            return project with { Blocks=project.Blocks.Select(b => b.Kind == BlockKind.Inspection ||
                b.Component?.Package == PcsLibrary.Id && b.Component.Inputs.Length == 0 ? Bind(project,b) : b).ToArray() };
        return project;
    }

    internal static Block Bind(VisualProject project,Block block)
    {
        int n = PcsCatalog.Resolve(block).Number;
        string table = project.Inspections!.Scopes.Single(s => s.Clause == n.ToString()).Table;
        var record = project.Tables!.Single(t => t.Key == table);
        return block with
        {
            Kind=BlockKind.Component, Values="",
            Component=new(PcsLibrary.Id,PcsLibrary.Key(n),[
                ..record.Parameters.Select(p => new Connection(p.Parameter,Value:p.Expected)),new("records",Table:table)])
        };
    }

    private static VisualProject Freeze(VisualProject project,PcsPlan plan)
    {
        plan.Validate();
        var library = project.Libraries!.Single(l => l.Pin.Id == PcsLibrary.Id).Content;
        var catalog = library.Catalog!;
        var previous = (project.Inspections?.Scopes ?? []).Select(s => s.Table).ToHashSet();
        var tables = (project.Tables ?? []).Where(t => !previous.Contains(t.Key)).ToList();
        var keys = tables.Select(t => t.Key).ToHashSet();
        var scopes = new List<InspectionScope>();
        foreach (var entry in catalog.Sections)
        {
            var node = library.Nodes.Single(n => n.Key == entry.Node);
            int n = PcsCatalog.All.SingleOrDefault(i => PcsLibrary.Key(i.Number) == entry.Node)?.Number ??
                throw new InvalidDataException($"未知的 PCS 项目 {entry.Node}");
            string prefix = "inspection_"+node.Key;
            string key = project.Inspections?.Scopes.SingleOrDefault(s => s.Clause == node.Clause)?.Table ?? prefix;
            for (int i=2;!keys.Add(key);i++) key = prefix + "_" + i;
            var table = PcsTable.Build(plan,n,key);
            tables.Add(table);
            scopes.Add(new(node.Clause,key,table.Scope!,InspectionSet.Rules(node,entry),PcsFiles.Element(plan.Preset(n))));
        }
        var header = PcsFiles.Element(plan with
        {
            Cases=[],Evidence=[],Measurements=plan.Measurements == null ? null : []
        });
        var rules = PcsFiles.RulesByCheck(library,scopes);
        var source = new InspectionSet(PcsLibrary.Id,plan.Session.Serial,header,
            plan.Cases.Select(c => new InspectionCase(c.Item.ToString(),c.Id,PcsFiles.Element(c with { Capture=null }))).ToArray(),
            (plan.Measurements ?? []).Select(r => new InspectionReading(r.Code,r.Location,r.Reference,r.Values)).ToArray(),
            plan.Evidence.Select(e => PcsFiles.Evidence(e,rules[e.CheckId])).ToArray(),scopes.ToArray(),"");
        var updated = (project with
        {
            Pcs=null,Inspections=source with { Digest=source.Fingerprint() },Tables=tables.ToArray()
        }).WithSchema();
        return updated with
        {
            Blocks=updated.Blocks.Select(b => b.IsPcsItem() ? Bind(updated,b) : b).ToArray()
        };
    }
}
