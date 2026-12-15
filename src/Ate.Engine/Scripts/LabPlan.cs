using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Scripts;

public sealed record Route(string Role, string Driver, string Channel, string Resource, string Unit);
public sealed record LibraryItem(string Name, string Role, string Command, string Method, string Unit, double Min, double Max);
public sealed record RecipeStep(string Item, double Argument, double Low, double High, string Group = "main", bool Enabled = true,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StepBindings? Bindings = null);
public sealed record Limits(double Low, double High);
public sealed record ProductSpec(string Product, double Nominal, double Resistance, Dictionary<string, Limits> Limits);
public sealed record LabPlan(string Product, double Nominal, double Resistance, string FaultStation,
    Route[] Routes, LibraryItem[] Library, RecipeStep[] Sequence,
    ProductSpec[]? Products = null, string UnseatedStation = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] VariableDefinition[]? Variables = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SdkVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SignalNetwork? Network = null)
{
    public static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(
            System.Text.Unicode.UnicodeRanges.BasicLatin, System.Text.Unicode.UnicodeRanges.CjkUnifiedIdeographs), RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public string Text() => JsonSerializer.Serialize(this, Format);
    public static LabPlan Blank => new("DUT", 5, 0.03, "", [], [], []);
    // Presets are copied into the editable sequence. Published limits always come from the actual steps.
    public LabPlan ApplyProduct(string name)
    {
        var spec = Products?.SingleOrDefault(p => p.Product == name)
            ?? throw new InvalidDataException("请先在台架中配置产品规格。");
        return this with
        {
            Product = spec.Product, Nominal = spec.Nominal, Resistance = spec.Resistance,
            Sequence = Sequence.Select(step => spec.Limits.TryGetValue(step.Item, out var bounds)
                ? step with { Low = bounds.Low, High = bounds.High } : step).ToArray()
        };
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
    internal static bool Unit(string? unit) => unit is "A" or "V" or "mA" or "mV" or "W" or "mW" or "Hz" or "Ohm" or "%" or "count";

    public void Validate()
    {
        static bool Group(string? path) => path?.Split('/') is { Length: <= 4 } parts && parts.All(Name);
        static bool Model(double v, double r) => double.IsFinite(v) && v is > 0 and <= 1000 &&
            double.IsFinite(r) && r is >= 0 and <= 1000;
        if (SdkVersion is not (null or ScriptSdk.Version))
            throw new InvalidDataException("lab.json 不支持脚本 SDK 版本 " + SdkVersion);
        if (!Name(Product) || !Model(Nominal, Resistance) || Products is { Length: > 32 } ||
            UnseatedStation is not ("" or "A" or "B" or "C" or "D") ||
            FaultStation is not ("" or "A" or "B" or "C" or "D") ||
            Routes is not { Length: <= 16 } || Library is not { Length: <= 64 } || Sequence is not { Length: <= 64 })
            throw new InvalidDataException("lab.json 产品、故障工位或容量无效。");
        var roles = new HashSet<string>();
        foreach (var r in Routes)
            if (r == null || !Name(r.Role) || !roles.Add(r.Role) || !Name(r.Driver) || !Name(r.Channel) ||
                !Name(r.Resource?.Replace("{station}", "A")) || !Unit(r.Unit))
                throw new InvalidDataException("lab.json 设备角色重复或路由无效。");
        var items = new HashSet<string>();
        foreach (var i in Library)
            if (i == null || !Name(i.Name) || !items.Add(i.Name) || !roles.Contains(i.Role) ||
                !Name(i.Command) || !Name(i.Method) || !Unit(i.Unit) || !double.IsFinite(i.Min) ||
                !double.IsFinite(i.Max) || i.Min > i.Max)
                throw new InvalidDataException("lab.json 测试项重复、未绑定或参数模式无效。");
        var products = new HashSet<string>();
        foreach (var p in Products ?? [])
            if (p == null || !Name(p.Product) || !products.Add(p.Product) || !Model(p.Nominal, p.Resistance) ||
                p.Limits == null || p.Limits.Any(pair => !items.Contains(pair.Key) || pair.Value is not { } limits ||
                    !double.IsFinite(limits.Low) || !double.IsFinite(limits.High) || limits.Low > limits.High))
                throw new InvalidDataException("lab.json 产品规格名称、测试项引用或限值无效。");
        foreach (var s in Sequence)
        {
            var i = Library.FirstOrDefault(i => i.Name == s?.Item);
            if (s == null || i == null || !Group(s.Group) || !double.IsFinite(s.Argument) ||
                s.Argument < i.Min || s.Argument > i.Max || !double.IsFinite(s.Low) || !double.IsFinite(s.High) || s.Low > s.High)
                throw new InvalidDataException("lab.json 序列引用、参数或规格错误。");
        }
        Network?.Validate(Routes);
        if (Variables != null || Sequence.Any(s => s.Bindings != null))
            foreach (var station in new[] { "A", "B", "C", "D" }) _ = new VariableFrame(this, station, "PREVIEW-" + station);
    }

    public string Tree(int selected = -1) => $"{Product}    {Nominal:G} V    {Resistance:G} Ω\n" +
        (UnseatedStation == "" ? "" : $"  工装未就位    {UnseatedStation}\n") +
        string.Join("\n", Routes.Select(r => $"  ├  {r.Role} → {r.Driver} / {r.Channel}    {r.Resource}")) +
        "\n\n测试项库\n" + string.Join("\n", Library.Select(i => $"  ├  {i.Name}    {i.Role}.{i.Command} → {i.Method}")) +
        "\n\n执行序列\n" + string.Join("\n", Sequence.Select((s, n) => $"  {(selected == n ? "▶" : s.Enabled ? "├" : "×")}  {n+1}   {s.Group} / {s.Item} ({s.Argument:G})    [{s.Low:G}, {s.High:G}]"));
}
