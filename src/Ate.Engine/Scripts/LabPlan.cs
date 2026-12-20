using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Scripts;

public sealed record Route(string Role, string Driver, string Channel, string Resource, string Unit);
public sealed record LibraryItem(string Name, string Role, string Command, string Method, string Unit, double Min, double Max,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Category = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Limits? ResultRange = null)
{
    internal void Validate()
    {
        if (!LabPlan.Name(Name) || !LabPlan.Name(Role) || !LabPlan.Name(Command) || !LabPlan.Name(Method) ||
            !LabPlan.Unit(Unit) || Category != null && !LabPlan.Name(Category))
            throw new InvalidDataException($"测试项 {Name} 的名称、分类、单位或命令无效。");
        if (!double.IsFinite(Min) || !double.IsFinite(Max) || Min > Max)
            throw new InvalidDataException($"测试项 {Name} 的参数范围无效。");
        if (ResultRange != null) CheckLimits(ResultRange, "结果范围");
    }

    internal void CheckLimits(Limits limits, string origin)
    {
        if (limits.Unit != null && limits.Unit != Unit)
            throw new InvalidDataException($"{origin} {Name} 单位冲突，期望 {Unit}，实际 {limits.Unit}。");
        if (!double.IsFinite(limits.Low) || !double.IsFinite(limits.High) || limits.Low > limits.High ||
            ResultRange != null && (limits.Low < ResultRange.Low || limits.High > ResultRange.High))
            throw new InvalidDataException($"{origin} {Name} 限值倒置或超出结果范围。");
    }
}
public sealed record RecipeStep(string Item, double Argument, double Low, double High, string Group = "main", bool Enabled = true,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StepBindings? Bindings = null);
public sealed record Limits(double Low, double High,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Unit = null);
public sealed record ProductSpec(string Product, double Nominal, double Resistance, Dictionary<string, Limits> Limits);
public sealed record LabPlan(string Product, double Nominal, double Resistance, string FaultStation,
    Route[] Routes, LibraryItem[] Library, RecipeStep[] Sequence,
    ProductSpec[]? Products = null, string UnseatedStation = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] VariableDefinition[]? Variables = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SdkVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SignalNetwork? Network = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OperatorPlan? Operator = null)
{
    public static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(
            System.Text.Unicode.UnicodeRanges.BasicLatin, System.Text.Unicode.UnicodeRanges.CjkUnifiedIdeographs), RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public string Text() => JsonSerializer.Serialize(this, Format);
    public static LabPlan Blank => new("DUT", 5, 0.03, "", [], [], []);
    // Presets are copied into the editable sequence. Published limits always come from the actual steps.
    public LabPlan ApplyProduct(string name)
    {
        var spec = Products?.SingleOrDefault(p => p.Product == name)
            ?? throw new InvalidDataException("请先在台架中配置产品规格。");
        foreach (var step in Sequence)
            if (spec.Limits.ContainsKey(step.Item) && step.Bindings is { } b && (b.Low != "" || b.High != ""))
                throw new InvalidDataException($"{step.Item} 已绑定限值表达式，请先解除绑定。");
        var applied = this with
        {
            Product = spec.Product, Nominal = spec.Nominal, Resistance = spec.Resistance,
            Sequence = Sequence.Select(step => spec.Limits.TryGetValue(step.Item, out var bounds)
                ? step with { Low = bounds.Low, High = bounds.High } : step).ToArray()
        };
        applied.Validate();
        return applied;
    }

    public static LabPlan Parse(string text)
    {
        try
        {
            var plan = JsonSerializer.Deserialize<LabPlan>(text, Format) ?? throw new InvalidDataException("台架为空。");
            plan.Validate();
            return plan;
        }
        catch (JsonException e) { throw new InvalidDataException($"lab.json 第 {e.LineNumber + 1} 行  {e.Message}", e); }
    }

    internal static bool Name(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 32 &&
        s.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');
    internal static bool Unit(string? unit) => unit is "A" or "V" or "mA" or "mV" or "W" or "mW" or "Hz" or "Ohm" or "%" or "count" or
        "°C" or "°C/s" or "s" or "ms" or "us" or "dB" or "dBV" or "deg" or "rad" or "kHz" or "V/V";

    public void Validate()
    {
        static bool Group(string? path) => path?.Split('/') is { Length: <= 4 } parts && parts.All(Name);
        static bool Model(double v, double r) => double.IsFinite(v) && v is > 0 and <= 1000 &&
            double.IsFinite(r) && r is >= 0 and <= 1000;
        if (SdkVersion is not (null or ScriptSdk.Version))
            throw new InvalidDataException("lab.json 不支持脚本 SDK 版本 " + SdkVersion);
        if (!Name(Product) || !Model(Nominal, Resistance) || Products is { Length: > 32 } ||
            (UnseatedStation != "" && !StationProfile.ValidId(UnseatedStation)) ||
            (FaultStation != "" && !StationProfile.ValidId(FaultStation)) ||
            Routes is not { Length: <= 16 } || Library is not { Length: <= 64 } || Sequence is not { Length: <= 64 })
            throw new InvalidDataException("lab.json 产品、故障工位或容量无效。");
        var roles = new HashSet<string>();
        foreach (var r in Routes)
            if (r == null || !Name(r.Role) || !roles.Add(r.Role) || !Name(r.Driver) || !Name(r.Channel) ||
                !Name(r.Resource?.Replace("{station}", "A")) || !Unit(r.Unit))
                throw new InvalidDataException("lab.json 设备角色重复或路由无效。");
        var items = new Dictionary<string, LibraryItem>(StringComparer.Ordinal);
        foreach (var item in Library)
        {
            if (item == null) throw new InvalidDataException("lab.json 测试项为空。");
            item.Validate();
            if (!items.TryAdd(item.Name, item) || !roles.Contains(item.Role))
                throw new InvalidDataException($"lab.json 测试项 {item.Name} 重复或未绑定角色 {item.Role}。");
            if (item.Method == "identity" && Routes.Single(r => r.Role == item.Role).Unit != item.Unit)
                throw new InvalidDataException($"lab.json 测试项 {item.Name} 与 {item.Role} 原始单位冲突。");
        }
        var products = new HashSet<string>();
        foreach (var p in Products ?? [])
        {
            if (p == null || !Name(p.Product) || !products.Add(p.Product) || !Model(p.Nominal, p.Resistance) || p.Limits == null)
                throw new InvalidDataException("lab.json 产品规格名称或模型无效。");
            foreach (var (key, limits) in p.Limits)
            {
                if (!items.TryGetValue(key, out var item) || limits == null)
                    throw new InvalidDataException($"lab.json 产品 {p.Product} 引用无效测试项 {key}。");
                item.CheckLimits(limits, p.Product);
            }
        }
        foreach (var s in Sequence)
        {
            if (s == null || !Name(s.Item) || !items.TryGetValue(s.Item, out var item) || !Group(s.Group) ||
                !double.IsFinite(s.Argument) || s.Argument < item.Min || s.Argument > item.Max)
                throw new InvalidDataException($"lab.json 序列引用、参数或规格错误，请核对分组和测试项 {s?.Item}。");
            item.CheckLimits(new(s.Low, s.High), "序列");
        }
        Operator?.Validate();
        Network?.Validate(Routes);
        if (Variables != null || Sequence.Any(s => s.Bindings != null))
            foreach (var station in new[] { "A", "B", "C", "D" }) _ = new VariableFrame(this, station, "PREVIEW-" + station);
    }

    public string Tree(int selected = -1) => $"{Product}    {Nominal:G} V    {Resistance:G} Ω\n" +
        (UnseatedStation == "" ? "" : $"  工装未就位    {UnseatedStation}\n") +
        string.Join("\n", Routes.Select(r => $"{r.Role}    {r.Driver} / {r.Channel}    {r.Resource}")) +
        "\n\n测试项库\n" + string.Join("\n", Library.Select(i => $"{i.Name}    {i.Role}.{i.Command}    {i.Method}")) +
        "\n\n执行序列\n" + string.Join("\n", Sequence.Select((s, n) => $"{n+1:00}    {s.Group}    {s.Item} ({s.Argument:G})    [{s.Low:G}, {s.High:G}]{(s.Enabled ? "" : "    禁用")}{(n == selected ? "    已选" : "")}"));
}
