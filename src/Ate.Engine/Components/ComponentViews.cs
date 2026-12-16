using Ate.Outputs;
using Ate.Visual;

namespace Ate.Components;

public static class ComponentViews
{
    // A template can only be selected by its own declared port. Never take a similarly
    // named template from another library or infer a preference from installation order.
    internal static void CheckDefaults(IEnumerable<ComponentLibrary> libraries)
    {
        var defaults = new Dictionary<ValueSignature,string>();
        foreach (var library in libraries)
        foreach (var node in library.Nodes.Where(n => n.UseViewByDefault))
        {
            var template = node.View!;
            var type = ValueSignature.Of(template.Inputs.Single().Type);
            string name = $"{library.Id}/{node.Key}/{template.Key}";
            if (!defaults.TryAdd(type,name))
                throw new InvalidDataException($"{type.Describe()} 默认组合模板冲突 · {defaults[type]} 与 {name}");
        }
    }

    internal static IEnumerable<Block> Targets(VisualProject project,TemplateOrigin origin)
    {
        var disabled=project.DisabledSteps();
        return project.Blocks.Where(b => !disabled.Contains(b.Id) && b.Component is { } call &&
            call.Package==origin.Package && project.ResolveComponent(call).View is { } template &&
            template.Key==origin.Template && template.Version==origin.Version);
    }

    // Retarget all public ports together. Keep the group's field choices, stable selector links,
    // time windows, titles and positions. A null station preserves any per-widget station overrides.
    public static ViewPage RebindGroup(this VisualProject project,ViewPage page,string group,string instance,string? station=null)
    {
        var members=page.Views.Where(v => v.Origin?.Group==group).ToArray();
        if (members.FirstOrDefault()?.Origin is not { Package.Length:>0 } origin)
            throw new InvalidDataException($"{page.Name} / {group} 缺少组件模板");
        CheckGroup(page,members);
        var target=Targets(project,origin).SingleOrDefault(b => b.Id==instance)
            ?? throw new InvalidDataException($"{page.Name} / {group} 找不到兼容实例 {instance}");
        var previous=project.Blocks.FirstOrDefault(b => b.Id==members[0].Binding.Source.Instance);
        bool follows=members.Length==page.Views.Length && page.Name==previous?.Title;
        var ports=OutputCatalog.For(project);
        PageView Bind(PageView view)
        {
            if (view.Origin?.Group!=group) return view;
            var source=view.Binding.Source;
            var address=source with { Instance=instance,Station=station ?? source.Station };
            var bound=view with { Binding=view.Binding with { Source=address } };
            LibraryReferences.CheckOrigin(project,bound);
            return bound;
        }
        var result=page with { Name=follows ? target.Title : page.Name,Views=page.Views.Select(Bind).ToArray() };
        result.RequireValid(ports,project.Operation.Order);
        return result;
    }

    internal static void CheckGroup(ViewPage page,PageView[] members)
    {
        var first=members[0];
        var source=first.Origin!;
        if (members.Any(v => v.Origin!.Package!=source.Package || v.Origin.Template!=source.Template ||
            v.Origin.Version!=source.Version ||
            source.Package!="" && v.Binding.Source.Instance!=first.Binding.Source.Instance))
            throw new InvalidDataException($"{page.Name} / {source.Group} 同一组合不能混合模板或组件实例");
    }

    // Recreate only unchanged groups, at the original origin. If the author has customized a group,
    // an upgrade must not silently discard those edits or revive deleted widgets.
    internal static VisualProject Upgrade(VisualProject before,VisualProject next)
    {
        if (before.Display is not { } design) return next;
        var changed=(next.Libraries ?? []).Where(l => before.Libraries?.Any(p =>
            p.Pin.Id==l.Pin.Id && p.Pin!=l.Pin)==true).Select(l => l.Pin.Id).ToHashSet();
        if (changed.Count==0) return next;
        OutputPort[]? priorPorts=null,ports=null;
        ViewPage Update(ViewPage page)
        {
            var replacements=new Dictionary<string,PageView[]>();
            foreach (var items in page.Views.Where(v => v.Origin!=null).GroupBy(v => v.Origin!.Group))
            {
                var members=items.ToArray();
                var origin=members[0].Origin!;
                if (!changed.Contains(origin.Package)) continue;
                CheckGroup(page,members);
                var source=members[0].Binding.Source.Instance;
                var call=before.Blocks.SingleOrDefault(b => b.Id==source)?.Component;
                InvalidDataException Error(string reason) => new($"{page.Name} / {items.Key} / {origin.Template} · {reason}，请先拆分为本地视图或重新绑定");
                if (call==null || call.Package!=origin.Package || before.ResolveComponent(call).View is not { } previous ||
                    previous.Key!=origin.Template || previous.Version!=origin.Version ||
                    next.ResolveComponent(call).View is not { } updated || updated.Key!=previous.Key)
                    throw Error("模板已移除或来源不匹配");
                if (LibraryFile.Encode(previous.Views).AsSpan().SequenceEqual(LibraryFile.Encode(updated.Views)))
                {
                    if (previous.Version!=updated.Version)
                        replacements[items.Key]=members.Select(v => v with
                        {
                            Origin=v.Origin! with { Version=updated.Version }
                        }).ToArray();
                    continue;
                }
                var anchor=previous.Views[0];
                var placed=members.FirstOrDefault(v => v.Id==items.Key+"_"+anchor.Id)?.Bounds;
                if (placed==null || members.Length!=previous.Views.Length) throw Error("组合已有增删");
                int x=placed.X-anchor.Bounds.X,y=placed.Y-anchor.Bounds.Y;
                var addresses=new Dictionary<string,OutputAddress>();
                foreach (var v in members)
                {
                    string key=v.Origin!.Input;
                    if (!addresses.TryAdd(key,v.Binding.Source) && addresses[key]!=v.Binding.Source)
                        throw Error("同一输入已单独绑定");
                }
                var empty=page with { Views=[] };
                var original=previous.Insert(empty,items.Key,x,y,addresses,priorPorts ??= OutputCatalog.For(before),
                    before.Operation.Order,origin.Package);
                static byte[] Ordered(PageView[] items) => LibraryFile.Encode(items.OrderBy(v => v.Id,StringComparer.Ordinal).ToArray());
                if (!Ordered(original.Views).AsSpan().SequenceEqual(Ordered(members)))
                    throw Error("本地布局或字段已修改");
                replacements[items.Key]=updated.Insert(empty,items.Key,x,y,addresses,ports ??= OutputCatalog.For(next),
                    next.Operation.Order,origin.Package).Views;
            }
            if (replacements.Count==0) return page;
            var seen=new HashSet<string>();
            var widgets=new List<PageView>();
            foreach (var v in page.Views)
            {
                if (v.Origin is not { } origin || !replacements.TryGetValue(origin.Group,out var group)) widgets.Add(v);
                else if (seen.Add(origin.Group)) widgets.AddRange(group);
            }
            return page with { Views=widgets.ToArray() };
        }
        var pages=design.Pages.Select(Update).ToArray();
        return next with { Display=design with { Pages=pages } };
    }
}
