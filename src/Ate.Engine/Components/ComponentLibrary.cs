using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Components;

public sealed record LibraryPin(string Id, int Version, string Digest)
{
    internal void Check()
    {
        if (!LibraryFile.Name(Id) || Version < 1 || Digest is not { Length:64 } || !Digest.All(char.IsAsciiHexDigitUpper))
            throw new InvalidDataException($"包标识、版本或 SHA-256 摘要无效 {Id}");
    }
    public override string ToString() => $"{Id}@{Version}";
}

public sealed record LockedLibrary(LibraryPin Pin, ComponentLibrary Content)
{
    internal void Check()
    {
        if (Content == null || Pin == null) throw new InvalidDataException("组件快照不完整");
        Pin.Check();
        Content.Validate();
        if (Pin != Content.Pin()) throw new InvalidDataException($"{Pin} 快照与锁定版本或摘要不一致");
    }
}

public sealed record Inlet(string Key, string Title, OutputType Type, TestValue? Default = null,
    double? Minimum = null, double? Maximum = null)
{
    public TestParameter Parameter() => Type.Port(Key) with { Minimum = Minimum, Maximum = Maximum };

    internal void Check(TestValue value)
    {
        try
        {
            Parameter().Validate(value);
            Type.Project(value);
        }
        catch (Exception e) when (e is TestPlanException or InvalidDataException)
        {
            throw new InvalidDataException($"{Title} ({Key}) 需要 {Type.Identity} {Type.Unit}，请检查范围、字段及单位",e);
        }
    }
}

public sealed record Outlet(string Key, string Title, OutputType Type, string From);
public sealed record Connection(string Key, string Source = "", string Output = "", TestValue? Value = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Table = null);
public sealed record ComponentCall(string Package, string Node, Connection[] Inputs, string Primary = "");
public sealed record Formula(string Id, BlockKind Kind, string[] Arguments, string Unit);
public sealed record ReportColumn(string Output, string Label, string Path = "");
public sealed record ComponentDefinition(string Key, string Title, Inlet[] Inputs, Outlet[] Outputs, Formula[] Steps)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public ManagedCall? Managed { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public ConditionProgram? Conditions { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public bool Checklist { get; init; }
    public bool Public { get; init; } = true;
    public int Stations { get; init; }
    public string Clause { get; init; } = "";
    public ReportColumn[] Report { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ViewTemplate? View { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool UseViewByDefault { get; init; }
}

public sealed record ComponentLibrary(string Id, int Version, string Title, ComponentDefinition[] Nodes)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public InspectionCatalog? Catalog { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public ItemMethod[]? Methods { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public ProgramBlueprint? Blueprint { get; init; }
    public int Schema { get; init; } = 1;
    public int Engine { get; init; } = 1;
    public int Controls { get; init; } = 1;
    public LibraryPin[] Dependencies { get; init; } = [];
    public LibraryPin Pin() => new(Id, Version, Convert.ToHexString(SHA256.HashData(LibraryFile.Encode(this))));
    public void Save(string path, bool overwrite = false) => LibraryFile.Save(this,path,overwrite);
    public static ComponentLibrary Read(string path) => LibraryFile.Read(path);

    public void Validate()
    {
        if (Schema != 1 || Engine != 1 || Controls != 1 || !LibraryFile.Name(Id) || Version < 1 ||
            !LibraryFile.Caption(Title) || Nodes is not { Length:<=128 } ||
            Nodes.Any(n => n == null) || (Methods == null && !Nodes.Any(n => n.Public)) || Nodes.DistinctBy(n => n.Key).Count() != Nodes.Length ||
            Dependencies is not { Length:<=16 } || Dependencies.Any(p => p == null) ||
            Dependencies.DistinctBy(p => p.Id).Count() != Dependencies.Length)
            throw new InvalidDataException($"组件包 {Id} 标识、能力、接口或依赖声明无效");
        foreach (var dep in Dependencies)
        {
            dep.Check();
            if (dep.Id == Id) throw new InvalidDataException($"{Id} 不能依赖自身");
        }
        MethodLibraries.Check(this);
        if(Blueprint!=null && (Methods==null || Blueprint.Environment==null || Blueprint.Flow==null ||
            Blueprint.Devices==null || Blueprint.Specs==null || !LibraryFile.Caption(Blueprint.Flow.Title)))
            throw new InvalidDataException("领域工程模板不完整");
        var templates = new HashSet<string>();
        foreach (var node in Nodes)
        {
            try
            {
                ComponentRules.Contract(node);
                if (node.View != null && !templates.Add(node.View.Key)) throw new InvalidDataException("包内模板键重复");
            }
            catch (InvalidDataException e) { throw new InvalidDataException($"{Id}@{Version} / {node.Key} / {e.Message}", e); }
        }
        ComponentViews.CheckDefaults([this]);
        Catalog?.Check(this);
        if (LibraryFile.Encode(this).Length > LibraryFile.Maximum)
            throw new InvalidDataException($"组件包 {Id} 过大");
    }
}

internal static class LibraryFile
{
    private const string Format = "ATE.NET/Library/1";
    internal const int Maximum = 2_000_000;
    private sealed record Envelope(string Format, LockedLibrary Library);
    internal static bool Name(string s) => OutputType.Id(s,true) && s.Split('.').All(k => OutputType.Id(k));
    internal static bool Caption(string s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 64 && !s.Any(char.IsControl);
    internal static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value,VisualProject.Json);

    internal static LockedLibrary Snapshot(ComponentLibrary library)
    {
        library.Validate();
        var copy = JsonSerializer.Deserialize<ComponentLibrary>(Encode(library),VisualProject.Json)!;
        return new(copy.Pin(),copy);
    }

    internal static void Save(ComponentLibrary library, string path, bool overwrite)
    {
        var bytes = Encode(new Envelope(Format,Snapshot(library)));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp,bytes); _ = Read(temp); File.Move(temp,path,overwrite); }
        finally { File.Delete(temp); }
    }

    internal static ComponentLibrary Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    internal static ComponentLibrary Read(Stream stream)
    {
        if (stream.Length is < 1 or > Maximum + 512) throw new InvalidDataException("组件包大小无效");
        try
        {
            var file = JsonSerializer.Deserialize<Envelope>(stream,VisualProject.Json);
            if (file is not { Format:Format, Library:not null }) throw new InvalidDataException("不支持的组件包格式");
            file.Library.Check();
            return file.Library.Content;
        }
        catch (JsonException e) { throw new InvalidDataException($"组件包字段无效 {e.Path}", e); }
    }
}
