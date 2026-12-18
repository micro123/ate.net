using Ate.Visual;

namespace Ate.Outputs;

public sealed record TemplateInput(string Key, OutputType Type)
{
    public OutputPort Port => new(Key,"value",Key,Type);
    public bool Accepts(OutputType other) => ValueSignature.Of(Type) == ValueSignature.Of(other) &&
        (Type.Limits?.Low == null || other.Limits?.Low != null) &&
        (Type.Limits?.High == null || other.Limits?.High != null) &&
        (Type.DisplayRange == null || other.DisplayRange != null);
}

// A template can be distributed without any project instance, station, row selection or measured value.
public sealed record ViewTemplate(string Key, string Name, int Version, TemplateInput[] Inputs, PageView[] Views)
{
    public void Validate()
    {
        if (!OutputType.Id(Key) || Version < 1 || Inputs is not { Length: >= 1 and <= 16 } ||
            Inputs.Any(i => i?.Type == null || !OutputType.Id(i.Key)) || Inputs.DistinctBy(i => i.Key).Count() != Inputs.Length ||
            Views is not { Length: >= 1 and <= 32 } || Views.Any(v => v?.Binding?.Source is not { Station: "" } || v.Origin != null))
            throw new InvalidDataException("模板接口、输入或布局无效，不允许递归引用");
        foreach (var t in Inputs)
        {
            ViewContract.CheckPublicTypes(t.Type);
            if (!Views.Any(v => v.Binding.Source.Instance == t.Key)) throw new InvalidDataException("模板输入未使用 " + t.Key);
        }
        new ViewPage(Key,Name,Views).RequireValid(Inputs.Select(i => i.Port));
    }

    public static ViewTemplate Extract(string key, string name, ViewPage page, IEnumerable<string> ids,
        OutputPort[] ports, out Dictionary<string,OutputAddress> defaults)
    {
        var selection = ids.ToHashSet();
        var views = page.Views.Where(v => selection.Contains(v.Id)).ToArray();
        if (views.Length < 1 || views.Length != selection.Count) throw new InvalidDataException("请选择要组成模板的视图");
        int x = views.Min(v => v.Bounds.X), y = views.Min(v => v.Bounds.Y);
        var names = views.Select((v,i) => (v.Id,Local:"v"+(i+1))).ToDictionary(a => a.Id,a => a.Local);
        var sources = views.Select(v => v.Binding.Source).Distinct().Select((s,i) => (s, Key:"input"+(i+1)))
            .ToDictionary(p => p.s,p => p.Key);
        defaults = sources.ToDictionary(p => p.Value,p => p.Key);
        var inputs = sources.Select(k =>
        {
            var input = ports.SingleOrDefault(p => p.Address(k.Key.Station) == k.Key)
                ?? throw new InvalidDataException("请先修复缺失的模板输入");
            return new TemplateInput(k.Value,input.Type.PublicType());
        }).ToArray();
        PageView Local(PageView view)
        {
            var binding = view.Binding;
            string alias = sources[binding.Source];
            return view with
            {
                Id = names[view.Id], Origin = null, Bounds = view.Bounds with { X = view.Bounds.X - x, Y = view.Bounds.Y - y },
                Binding = Remap(binding, binding.Source with { Instance = alias, Output = "value", Station = "" },
                    k => names.GetValueOrDefault(k) ?? throw new InvalidDataException("请把关联表格一起选入模板 " + k))
            };
        }
        var result = new ViewTemplate(key,name,1,inputs,views.Select(Local).ToArray());
        result.Validate();
        return result;
    }

    internal static ViewSelection Remap(ViewSelection b, OutputAddress address, Func<string,string> id) => b with
    {
        Source = address,
        Rows = b.Rows?.Select(r => r.SelectedBy == "" ? r : r with { SelectedBy = id(r.SelectedBy) }).ToArray()
    };

    public ViewPage Insert(ViewPage page, string group, int x, int y, IReadOnlyDictionary<string,OutputAddress> addresses,
        OutputPort[] ports, string order = "ABCD", string package = "")
    {
        Validate();
        if (addresses.Count != Inputs.Length || page.Views.Any(v => v.Origin?.Group == group))
            throw new InvalidDataException("模板输入数量错误或实例重名");
        foreach (var input in Inputs)
        {
            if (!addresses.TryGetValue(input.Key,out var a) || a == null ||
                !ports.Any(p => p.Address(a.Station) == a && input.Accepts(p.Type)))
                throw new InvalidDataException($"模板 {Name} 输入 {input.Key} 需要 {input.Type.Identity}");
        }
        PageView Bind(PageView view)
        {
            string alias = view.Binding.Source.Instance;
            string Id(string key) => group + "_" + key;
            return view with
            {
                Id = Id(view.Id),
                Origin = new(package,Key,Version,group,alias),
                Bounds = view.Bounds with { X = x + view.Bounds.X, Y = y + view.Bounds.Y },
                Binding = Remap(view.Binding,addresses[alias],Id)
            };
        }
        var target = page with { Views = [..page.Views,..Views.Select(Bind)] };
        target.RequireValid(ports,order);
        return target;
    }
}

public sealed record ViewDesign(ViewPage[] Pages, ViewTemplate[] Templates, int Version = 1)
{
    public void ValidateShape()
    {
        if (Version != 1 || Pages is not { Length: <= 24 } || Templates is not { Length: <= 32 } ||
            Pages.Any(p => p == null) || Templates.Any(t => t == null) ||
            Pages.DistinctBy(p => p.Id).Count() != Pages.Length || Templates.DistinctBy(t => t.Key).Count() != Templates.Length)
            throw new InvalidDataException("页面或模板版本、数量、标识无效");
        foreach (var p in Pages) p.ValidateShape();
        foreach (var t in Templates) t.Validate();
    }

    public void Check(VisualProject project)
    {
        ValidateShape();
        var ports = OutputCatalog.For(project);
        foreach (var port in ports) ViewContract.CheckPublicTypes(port.Type);
        ViewPage.RequireValid(Pages,ports,project.Operation.Order);
        foreach (var page in Pages)
        {
            foreach (var group in page.Views.Where(v => v.Origin!=null).GroupBy(v => v.Origin!.Group))
                Components.ComponentViews.CheckGroup(page,group.ToArray());
            foreach (var view in page.Views)
                Components.LibraryReferences.CheckOrigin(project,view);
            foreach (var view in page.Views)
                if (view.Origin is { Package: "" } o &&
                    !Templates.Any(t => t.Key == o.Template && t.Version == o.Version && t.Inputs.Any(i => i.Key == o.Input)))
                    throw new InvalidDataException($"{page.Id} / {view.Id} 缺少模板 {o.Template}@{o.Version} 或输入 {o.Input}");
        }
    }
}
