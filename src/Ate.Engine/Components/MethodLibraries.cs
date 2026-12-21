using Ate.Visual;

namespace Ate.Components;

public static class MethodLibraries
{
    public static ComponentLibrary ExportMethod(this VisualProject project,string method,string library,int version)
    {
        project.Validate();
        var item = project.Program?.Items.SingleOrDefault(m=>m.Id==method)
            ?? throw new InvalidDataException("找不到测试项 "+method);
        var packages = item.Body.Select(s=>s.Node.Component?.Package).OfType<string>().Distinct();
        var result = new ComponentLibrary(library, version, item.Title, [])
        {
            Methods = [item with { Library=null }],
            Dependencies = [..packages.Select(id=>project.Libraries!.Single(l=>l.Pin.Id==id).Pin)]
        };
        return LibraryFile.Snapshot(result).Content;
    }

    internal static void Check(ComponentLibrary library)
    {
        if (library.Methods is not {} methods) return;
        if (methods.Length is <1 or >64 || methods.Any(m=>m==null || m.Library!=null) ||
            methods.DistinctBy(m=>m.Id).Count()!=methods.Length)
            throw new InvalidDataException("方法库定义无效");
        foreach (var method in methods)
        {
            if (method.Inputs==null || method.Outputs==null || method.Locals==null ||
                method.Inputs.Concat(method.Outputs).Concat(method.Locals).Any(v=>v==null) ||
                method.Body==null || method.Body.Any(p=>p?.Node==null || p.Node.Component?.Inputs?.Any(c=>c==null)==true))
                throw new InvalidDataException("方法声明不完整");
            var probe = new TestProgram(TestEnvironment.Empty,new("check",[],
                [ProgramStep.Call("check",method.Title,method.Id) with {Revision=method.Version}],[],[]),[method]);
            probe.Expand();
            foreach (var step in method.Body)
                if (step.Node.Component is {} c && c.Package!=library.Id &&
                    !library.Dependencies.Any(d=>d.Id==c.Package))
                    throw new InvalidDataException("测试方法缺少组件依赖 "+c.Package);
        }
    }

    private static ItemMethod Resolve(VisualProject project,string library,string id)
    {
        var source = project.Libraries?.SingleOrDefault(l=>l.Pin.Id==library)?.Content.Methods?.SingleOrDefault(m=>m.Id==id)
            ?? throw new InvalidDataException($"缺少测试方法 {library}.{id}");
        return System.Text.Json.JsonSerializer.Deserialize<ItemMethod>(LibraryFile.Encode(source),VisualProject.Json)!
            with { Library=library };
    }

    public static VisualProject UseMethod(this VisualProject project,string library,string id)
    {
        var program=TestProgram.Import(project);
        var method=Resolve(project,library,id);
        return (program with {Items=[..program.Items,method]}).Apply(project);
    }

    internal static void CheckBindings(VisualProject project)
    {
        foreach (var item in project.Program!.Items)
            if (item.Library is {} id && !LibraryFile.Encode(item).AsSpan().SequenceEqual(LibraryFile.Encode(Resolve(project,id,item.Id))))
                throw new InvalidDataException($"测试项 {item.Id} 与锁定的库不一致，请复制为本地方法后编辑");
    }

    internal static IEnumerable<string> Usage(VisualProject project,string library)
    {
        if (project.Program is not {} p) yield break;
        foreach (var item in p.Items.Where(m=>m.Library==library))
        {
            yield return "测试项 "+item.Title;
            foreach (var flow in (p.OtherFlows??[]).Prepend(p.Flow))
                foreach (var step in flow.Setup.Concat(flow.Main).Where(s=>s.Method==item.Id))
                    yield return $"{flow.Title} / {step.Node.Id} · {step.Node.Title}";
        }
    }

    internal static VisualProject Refresh(VisualProject project)
    {
        if (project.Program is not {} p || !p.Items.Any(i=>i.Library!=null)) return project;
        var items = p.Items.Select(i=>i.Library is {} id ? Resolve(project,id,i.Id) : i).ToArray();
        var versions=items.ToDictionary(m=>m.Id,m=>m.Version);
        ProgramStep Rebind(ProgramStep s)=>s.Method==""?s:s with {Revision=versions[s.Method]};
        ProductFlow Update(ProductFlow f)=>f with {Setup=[..f.Setup.Select(Rebind)],Main=[..f.Main.Select(Rebind)]};
        return (p with { Items=items, Flow=Update(p.Flow), OtherFlows=p.OtherFlows?.Select(Update).ToArray() }).Apply(project);
    }
}
