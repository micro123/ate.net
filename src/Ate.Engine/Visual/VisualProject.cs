using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ate.Scripts;
using Ate.Outputs;
using Ate.Components;
using Ate.Devices;

namespace Ate.Visual;

[JsonConverter(typeof(JsonStringEnumConverter<BlockKind>))]
public enum BlockKind
{
    Group, Sweep, IfFail, IfPass, Break, Supply, Load, Read, Check, ErrorPercent, Wait, Note,
    Retest, Capture, Filter, Rms, Span, Spectrum, Gain, Script, Probe, Mean, Minimum, Maximum, StdDev,
    Report, Constant, Absolute, Add, Subtract, Multiply, Divide, Ratio, Lesser, Greater, ConvertUnit,
    Repeat, Continue, IfInside, IfOutside, Call, Parallel, Cleanup, Inspection, Channel, Window, Component, Device, Panel,
    CrossingFrequency, DutyCycle
}

public sealed record DiagramPosition(int X, int Y);

public sealed record WaveSampling(int Count, double PeriodMs, double Hertz)
{
    public static readonly WaveSampling Original = new(64,1000d/64,4);
    public const int Maximum = 1_000_000;

    public void Validate()
    {
        if (Count is < 2 or > Maximum || !double.IsFinite(PeriodMs) || PeriodMs is < 0.000001 or > 86400000 ||
            !double.IsFinite(Hertz) || Hertz <= 0 || Hertz * PeriodMs >= 500)
            throw new InvalidDataException("采样点数应为 2 至 1000000，周期须为正且采样率须高于信号频率的两倍");
    }
}

public sealed record Block(string Id, BlockKind Kind, string Title, string Parent = "", string Input = "",
    double Value = 0, double Low = 0, double High = 0, string Unit = "", string Values = "",
    string Device = "", string Spec = "", string Code = "", int X = 0, int Y = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ComponentCall? Component { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeviceAction? Action { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PanelAction? Panel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimpleSharp.TestEngine.TestValue? Settings { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiagramPosition? DataPosition { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WaveSampling? Sampling { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InputB { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; init; }
    public bool Loop => Kind is BlockKind.Sweep or BlockKind.Repeat;
    public bool Condition => Kind is BlockKind.IfInside or BlockKind.IfOutside;
    public bool Container => Loop || Condition || Kind is BlockKind.Group or BlockKind.IfFail or BlockKind.IfPass or BlockKind.Parallel or BlockKind.Cleanup;
    public bool HasOutput => Kind == BlockKind.Panel ? Panel?.Operation is PanelOperation.Read or PanelOperation.Assert :
        Kind == BlockKind.Device ? Action is { Result.Length: > 0 } :
        Kind == BlockKind.Component ? Judge : Loop || !Container && Kind is not (BlockKind.Break or BlockKind.Continue or BlockKind.Call or BlockKind.Inspection);
    public bool Wave => Kind is BlockKind.Capture or BlockKind.Filter or BlockKind.Channel or BlockKind.Window ||
        Kind == BlockKind.Device && Action is { Wave: true };
    public bool Judge => Panel?.Operation == PanelOperation.Assert || Component is { Primary.Length:>0 } ||
        Kind is BlockKind.Check or BlockKind.ErrorPercent or BlockKind.Retest;
}

public sealed record SimLink(string Ending = "LF", string Response = "数值", int DelayMs = 0, int TimeoutMs = 1000);
public sealed record Instrument(string Id, string Kind, string Channel, string Command, double Scale = 1,
    double Offset = 0, string Port = "", string Resource = "", int X = 0, int Y = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimLink? Link { get; init; }
}
public sealed record Spec(string Name, string Unit, double Low, double High, string Model = "");
public sealed record Tile(string Field, int X, int Y, int Width, int Height, string Text = "");
public sealed record VisualProject(string Name, Block[] Blocks, int Schema = 1)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestProgram? Program { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TimeoutMinutes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PcsPlan? Pcs { get; init; }
    public Instrument[] Devices { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeviceRole[]? DeviceRoles { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompositeSetup? Composition { get; init; }
    public Spec[] Specs { get; init; } = [];
    public string Model { get; init; } = "DC5";
    public double Nominal { get; init; } = 5.01;
    public double Resistance { get; init; } = 0.03;
    public string FaultStation { get; init; } = "D";
    public OperatorPlan Operator { get; init; } = OperatorPlan.Default;
    public Tile[] Dashboard { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReportTemplate? Template { get; init; }
    public Tile[] Report { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewDesign? Display { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LockedLibrary[]? Libraries { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordSet[]? Tables { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InspectionSet? Inspections { get; init; }

    [JsonIgnore] public bool HasInspectionPlan => Inspections != null || Pcs != null;
    [JsonIgnore] public bool HasPanel => Blocks?.Any(b => b?.Kind == BlockKind.Panel) == true;
    [JsonIgnore] public string RequiredSerial => Inspections?.Serial ?? Pcs?.Session.Serial ?? "";
    [JsonIgnore] public OperatorPlan Operation => HasPanel ? Operator with
    {
        Caption = Operator.Caption == OperatorPlan.Default.Caption ? "直流监视器 · 联合仿真" : Operator.Caption,
        StartLabel = Operator.StartLabel == OperatorPlan.Default.StartLabel ? "启动联合仿真" : Operator.StartLabel,
        Order = "A", Layout = "rows"
    } : Inspections?.Library(this).Content.Catalog is { } catalog
        ? Operator.ApplyPolicy(catalog) : Pcs == null ? Operator : Operator.PcsLayout();
    public VisualProject WithDisplay(ViewDesign? design) => (this with { Display = design }).WithSchema();
    internal VisualProject WithSchema() => this with { Schema = RequiredSchema };
    internal DeviceSampling? InstrumentSampling(Block node) => node.Kind == BlockKind.Device && node.Wave
        ? DeviceRoles!.Single(r => r.Id == node.Device).Driver.Domain
            .Resolve(node.Action).Acquisition!(node.Settings!) : null;
    private int RequiredSchema => DeviceRoles?.Any(r=>r?.Driver?.Interface!=null && r.Driver.Domain.MinimumRunner>=10)==true ||
        Blocks?.Any(b => b?.Kind is BlockKind.CrossingFrequency or BlockKind.DutyCycle) == true ? 10 :
        Composition != null ||
        DeviceRoles?.Any(r=>r?.Driver?.Interface!=null && r.Driver.Domain.MinimumRunner>=9)==true ? 9 :
        DeviceRoles?.Any(r=>r?.Driver?.RequestLeases==true)==true ||
        Program?.Environment?.Segmented==true || Program?.UsesStructuredValues==true || Program?.OtherFlows != null || Program?.NestedCalls==true || Libraries?.Any(l=>l?.Content?.Methods!=null)==true ? 8 :
        Program != null ? 7 : DeviceRoles?.Any(r => r?.Waveforms != null || r?.Link?.Model != null ||
        r?.Driver?.Definition != null && r.Driver.Domain.ReaderVersion == 6) == true ? 6 :
        DeviceRoles?.Any(r => r?.Driver?.Definition != null) == true ? 5 :
        HasPanel ? 4 : DeviceRoles != null
        ? DeviceRoles.Any(r => r?.Driver?.Interface != null && r.Driver.Domain.ReaderVersion >= 4) ? 4 : 3
        : RequiresNewReader ? 2 : 1;
    private bool RequiresNewReader => Inspections != null || Display != null || Libraries != null || Tables != null || Blocks?.Any(b => b?.Sampling != null || b?.Component != null) == true;
    internal int MaximumBytes => Pcs != null || Tables != null || Inspections != null ? 64_000_000 : Libraries == null ? 4_000_000 : 12_000_000;

    internal static readonly JsonSerializerOptions Json = new(RunPackage.Strict) { IgnoreReadOnlyProperties = true, MaxDepth = 48 };
    public byte[] Bytes() => JsonSerializer.SerializeToUtf8Bytes(this, Json);
    public string Digest() => Convert.ToHexString(SHA256.HashData(Bytes()));
    public static VisualProject Read(string path) => Read(path, default);

    internal static VisualProject Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        if (file.Length > 64_000_000) throw new InvalidDataException("工程过大");
        var project = JsonSerializer.Deserialize<VisualProject>(file, Json) ?? throw new InvalidDataException("空工程");
        project.Validate();
        if (file.Length > project.MaximumBytes) throw new InvalidDataException("工程过大");
        project.CheckRecordings(token);
        return project;
    }

    internal void CheckRecordings(CancellationToken token, Action<string,int>? progress = null)
    {
        int done = 0;
        foreach (var table in Tables ?? [])
            foreach (var item in table.Records)
            {
                token.ThrowIfCancellationRequested();
                item.Verify(token);
                progress?.Invoke(item.Row,++done);
            }
        foreach (var row in Pcs?.Cases ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (row.Capture == null) continue;
            try { row.Capture.ReadSamples(row, token); }
            catch (InvalidDataException e) { throw new InvalidDataException($"{row.Id}  {e.Message}", e); }
            progress?.Invoke(row.Id, ++done);
        }
        token.ThrowIfCancellationRequested();
    }

    public void Save(string path, bool overwrite = true)
    {
        Validate();
        var bytes = Bytes();
        if (bytes.Length > MaximumBytes)
            throw new InvalidDataException("工程过大，请减少记录或按项目拆分");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, bytes); File.Move(temp, path, overwrite); }
        finally { File.Delete(temp); }
    }

    // The ordered array is a preorder traversal. An input must already exist in the current or an enclosing scope.
    public void Validate()
    {
        ScriptRelease.ValidName(Name);
        if (Schema != RequiredSchema || Blocks is not { Length: <= 512 } || Devices == null || Specs == null ||
            Dashboard == null || Report == null || Operator == null || !double.IsFinite(Nominal) ||
            !double.IsFinite(Resistance) || Resistance < 0 || (FaultStation != "" && !StationProfile.ValidId(FaultStation)))
            throw new InvalidDataException("工程版本、模型或规模无效");
        if (TimeoutMinutes is < 1 or > 1440) throw new InvalidDataException("运行时限应为 1 至 1440 分钟");
        Operator.Validate();
        Pcs?.Validate();
        if (Tables != null) RecordSet.Check(Tables,(Pcs?.Cases ?? []).Sum(c => (long)c.Count * (c.Capture?.Mapping.Length ?? 0)));
        if (Libraries != null)
        {
            if (Libraries.Length == 0) throw new InvalidDataException("空引用表应省略");
            LibraryReferences.Check(Libraries);
        }
        Inspections?.Validate(this);
        DashboardLayout.Validate(Dashboard);
        Display?.ValidateShape();
        if (Operation.Order.Length == 1 && Dashboard.Any(t => t.Field != "文本" &&
            !t.Field.EndsWith(" A") && !t.Field.EndsWith(" " + DashboardLayout.Current)))
            throw new InvalidDataException("当前工程仅使用 A 工位，请先调整操作台信息卡绑定");
        Template?.Validate();
        var stack = new List<string> { "" };
        var seen = new Dictionary<string, Block>();
        foreach (var b in Blocks)
        {
            if (b == null || !Enum.IsDefined(b.Kind) || string.IsNullOrWhiteSpace(b.Title) || b.Title.Length > 64 ||
                string.IsNullOrWhiteSpace(b.Id) || b.Id.Length > 48 || !b.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ||
                b.Input == null || b.Device == null || b.Code == null || b.Values == null || b.Spec == null || b.Unit == null ||
                !double.IsFinite(b.Value) || !double.IsFinite(b.Low) || !double.IsFinite(b.High))
                throw new InvalidDataException("节点字段无效");
            ComponentRules.Shape(this,b);
            PanelActions.Shape(b);
            if (b.Sampling != null)
            {
                if (b.Kind != BlockKind.Capture || b.Unit != "V") throw new InvalidDataException("仅仿真正弦电压源支持采样配置");
                b.Sampling.Validate();
            }
            int level = stack.IndexOf(b.Parent);
            if (b.Kind == BlockKind.Inspection)
            {
                if (Pcs == null) throw new InvalidDataException("检测项目缺少储能变流器方案");
                PcsCatalog.Resolve(b);
            }
            if (level < 0 || level > 12) throw new InvalidDataException($"{b.Title} 所属结构无效");
            stack.RemoveRange(level + 1, stack.Count - level - 1);
            if (b.Input != "" && (!seen.TryGetValue(b.Input, out var source) || !stack.Contains(source.Parent)))
                throw new InvalidDataException($"{b.Title} 输入必须来自同层或外层的上游节点");
            if (b.Input != "" && !Signals.Accepts(b, seen[b.Input], stack))
                throw new InvalidDataException($"{b.Title} 输入类型、单位或遍历范围不匹配");
            if (b.Kind == BlockKind.Channel && b.Values != "" && !Signals.Sources(this).Contains((b.Values, b.Unit)))
                throw new InvalidDataException($"{b.Title} 缺少原始通道，请先解除引用");
            if (b.Input != "" && Signals.WaveInput(b.Kind) && b.Unit != Signals.OutputUnit(b.Kind, seen[b.Input].Unit))
                throw new InvalidDataException($"{b.Title} 输出单位不匹配");
            if (b.InputB is { } second)
            {
                if (!ScalarMath.Binary(b.Kind) || !seen.TryGetValue(second, out var other) || !Signals.Accepts(b, other, stack))
                    throw new InvalidDataException($"{b.Title} 输入 B 必须来自作用域内的上游数值");
                if (b.Input != "" && (b.Unit.Length > 32 || b.Unit != ScalarMath.Unit(b.Kind, seen[b.Input].Unit, other.Unit)))
                    throw new InvalidDataException($"{b.Title} 输出单位与输入不匹配，请重新连接");
            }
            if (!seen.TryAdd(b.Id, b)) throw new InvalidDataException("节点标识重复");
            if (b.Container) stack.Add(b.Id);
        }
        SimDriver.Validate(this);
        DeviceHost.Validate(this);
        var specs = new HashSet<(string, string)>();
        foreach (var spec in Specs)
            if (spec == null || string.IsNullOrWhiteSpace(spec.Name) || spec.Model == null || string.IsNullOrWhiteSpace(spec.Unit) ||
                !double.IsFinite(spec.Low) || !double.IsFinite(spec.High) || spec.Low > spec.High || !specs.Add((spec.Name, spec.Model)))
                throw new InvalidDataException("规格名称、型号、单位或范围无效");
        foreach (var b in Blocks.Where(b => b.Spec != "")) Resolve(b);
        Program?.Validate(this);
        Composition?.Validate(this);
    }

    public HashSet<string> DisabledSteps()
    {
        var ids = new HashSet<string>();
        foreach (var b in Blocks)
            if (b.Disabled || ids.Contains(b.Parent)) ids.Add(b.Id);
        return ids;
    }

    public Block Resolve(Block b)
    {
        if (b.Component != null) return ComponentRules.Resolve(this,b);
        if (b.Spec == "") return b;
        var spec = Specs.FirstOrDefault(s => s.Name == b.Spec && s.Model == Model)
            ?? Specs.FirstOrDefault(s => s.Name == b.Spec && s.Model == "");
        if (spec == null || !b.Judge || spec.Unit != b.Unit)
            throw new InvalidDataException(b.Title + " 规格缺失或单位不匹配");
        return b with { Low = spec.Low, High = spec.High };
    }
}
