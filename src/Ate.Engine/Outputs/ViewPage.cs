using System.Text.Json.Serialization;
using Ate.Visual;

namespace Ate.Outputs;

public sealed record ViewBounds(int X, int Y, int Width, int Height)
{
    public bool Inside => Width is >= 1 and <= DashboardLayout.Columns && Height is >= 1 and <= DashboardLayout.Rows &&
        X >= 0 && X <= DashboardLayout.Columns - Width && Y >= 0 && Y <= DashboardLayout.Rows - Height;
    public bool Overlaps(ViewBounds b) => X < b.X + b.Width && b.X < X + Width && Y < b.Y + b.Height && b.Y < Y + Height;
}

public sealed record TemplateOrigin(string Package, string Template, int Version, string Group, string Input);
public sealed record PageView(string Id, string Title, ViewSelection Binding, string View, int Version, ViewBounds Bounds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Precision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public TemplateOrigin? Origin { get; init; }
    public static PageView Create(string id, string title, OutputPort port, ViewSelection binding, int x, int y,
        string? mode = null, int? w = null, int? h = null)
    {
        var descriptor = ViewContract.Match(binding.Check(port),mode);
        return new(id,title,binding,descriptor.Key,descriptor.Version,new(x,y,w ?? descriptor.Width,h ?? descriptor.Height));
    }
}

public sealed record PageIssue(string Page, string View, string Field, string Message)
{
    public override string ToString() => string.Join(" / ", new[] { Page,View,Field,Message }.Where(s => s != ""));
}

public sealed record ViewPage(string Id, string Name, PageView[] Views)
{
    public void ValidateShape()
    {
        if (!OutputType.Id(Id) || string.IsNullOrWhiteSpace(Name) || Name.Length > 64 || Name.Any(char.IsControl) ||
            Views is not { Length: <= 32 }) throw new InvalidDataException("页面标识、名称或规模无效");
        HashSet<string> ids = [];
        foreach (var item in Views)
        {
            if (item?.Binding is not { Source: { } s, Field: { Length: <= 640 }, Expected: not null } ||
                item.Binding.Rows?.Length > 6 || item.Binding.Rows?.Any(r => r == null) == true ||
                item.Binding.Columns?.Length > 128 || item.Binding.Columns?.Any(c => c == null) == true ||
                !OutputType.Id(item.Id) || !ids.Add(item.Id) || !OutputType.Id(s.Instance,true) ||
                !OutputType.Id(s.Output,true) || s.Station == null || s.Invocation == null ||
                item.Bounds == null || !OutputType.Id(item.View,true) ||
                string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 96 || item.Title.Any(char.IsControl))
                throw new InvalidDataException($"{Name} 视图标识、来源或名称无效");
            if (item.Origin is { } origin && (!OutputType.Id(origin.Template,true) || origin.Version < 1 ||
                !OutputType.Id(origin.Group) || !OutputType.Id(origin.Input) ||
                origin.Package != "" && !OutputType.Id(origin.Package,true)))
                throw new InvalidDataException($"{Name} 模板来源无效");
        }
    }

    public PageIssue[] Check(IEnumerable<OutputPort> ports, string order = "ABCD") =>
        Check(ports.ToDictionary(p => (p.Instance,p.Output)), order);

    private PageIssue[] Check(Dictionary<(string Instance,string Output),OutputPort> directory, string order)
    {
        ValidateShape();
        var index = Views.ToDictionary(v => v.Id);
        var errors = new List<PageIssue>();
        foreach (var v in Views)
        {
            var b = v.Binding;
            var s = b.Source;
            void Issue(string reason) => errors.Add(new(Id,v.Id,b.Field,reason));
            if (s.Station != "" && (s.Station.Length != 1 || !order.Contains(s.Station)))
                Issue("工位不可用 " + s.Station);
            if (!v.Bounds.Inside) Issue("超出 12 × 8 布局");
            foreach (var other in Views.TakeWhile(o => o != v))
                if (v.Bounds.Overlaps(other.Bounds)) Issue("与视图 " + other.Id + " 重叠");
            if (v.Precision is < 0 or > 9) Issue("小数位需要 0 至 9");
            if (!directory.TryGetValue((s.Instance,s.Output), out var port))
            {
                Issue($"找不到公开输出 {s.Instance}.{s.Output}");
                continue;
            }
            try
            {
                int depth = 0;
                void Follow(RowSelection row)
                {
                    // A dependency must be the exact table prefix. Depth strictly decreases, so cycles are impossible.
                    if (!index.TryGetValue(row.SelectedBy,out var table) || table.View != "table" ||
                        table.Binding.Source != s || table.Binding.Field != row.Table ||
                        !(table.Binding.Rows ?? []).SequenceEqual(b.Rows!.Take(depth)))
                        Issue($"选行来源 {row.SelectedBy} 与 {v.Id} 不是同一实例、工位、调用及表，或存在循环");
                }
                var type = b.Check(port, row => { depth = Array.IndexOf(b.Rows!,row); Follow(row); });
                var descriptor = ViewContract.Match(type,v.View,v.Version);
                if (v.Bounds.Width < descriptor.Width || v.Bounds.Height < descriptor.Height)
                    Issue($"{descriptor.Name} 至少 {descriptor.Width} × {descriptor.Height}");
                if (b.Window != null && v.View is not ("trend" or "samples"))
                    Issue("只有趋势图和样本表可以限定显示区间");
            }
            catch (InvalidDataException e) { Issue(e.Message); }
        }
        return errors.ToArray();
    }

    public void RequireValid(IEnumerable<OutputPort> ports, string order = "ABCD") =>
        RequireValid([this], ports, order);

    // Raw results can have one page per port. Index the catalog once for the whole set.
    public static void RequireValid(IEnumerable<ViewPage> pages, IEnumerable<OutputPort> ports, string order = "ABCD")
    {
        var directory = ports.ToDictionary(p => (p.Instance,p.Output));
        foreach (var page in pages)
        {
            var issues = page.Check(directory,order);
            if (issues.Length > 0) throw new InvalidDataException(string.Join("；",issues.Select(e => e.ToString())));
        }
    }

    public ViewBounds? Space(int width, int height)
    {
        if (width is < 1 or > DashboardLayout.Columns || height is < 1 or > DashboardLayout.Rows) return null;
        for (int y = 0; y <= DashboardLayout.Rows - height; y++)
            for (int x = 0; x <= DashboardLayout.Columns - width; x++)
            {
                var candidate = new ViewBounds(x,y,width,height);
                if (!Views.Any(v => candidate.Overlaps(v.Bounds))) return candidate;
            }
        return null;
    }
}
