using Ate.Visual;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ate.Scripts;
using Ate.Devices;

namespace Ate;

// Self-contained snapshot. Reading a package never executes project code.
public sealed class RunPackage : IDisposable
{
    private EnvironmentOwner? _environment;
    public ResourceView[] Resources => _environment?.Snapshot()??[];
    public void Dispose() => _environment?.Dispose();
    internal const string Format = "ATE.NET/Simulation/1";
    internal sealed record Envelope(string Format, ScriptRelease Release, string Checksum);
    internal static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 12
    };
    private const string VisualFormat = "ATE.NET/Visual/1";
    private const string ComposedFormat = "ATE.NET/Visual/2";
    private const string DeviceFormat = "ATE.NET/Visual/3";
    private const string InstrumentFormat = "ATE.NET/Visual/4";
    private const string CustomDeviceFormat = "ATE.NET/Visual/5";
    private const string SeriesFormat = "ATE.NET/Visual/6";
    private const string ProgramFormat = "ATE.NET/Visual/7";
    private const string ExtensionFormat = "ATE.NET/Visual/8";
    private const string CompositeFormat = "ATE.NET/Visual/9";
    private const string TimingFormat = "ATE.NET/Visual/10";
    public const int VisualReaderVersion = 10;
    private sealed record VisualEnvelope(string Format, int Version, VisualProject Project, string Checksum)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MinimumRunner { get; init; }
    }

    private static VisualEnvelope EnvelopeFor(VisualProject project, int version) =>
        project.Schema == 1 ? new(VisualFormat,version,project,"") :
        project.Schema == 2 ? new(ComposedFormat,version,project,"") { MinimumRunner = 2 } :
        project.Schema == 3 ? new(DeviceFormat,version,project,"") { MinimumRunner = 3 } :
        project.Schema == 4 ? new(InstrumentFormat,version,project,"") { MinimumRunner = 4 } :
        project.Schema == 5 ? new(CustomDeviceFormat,version,project,"") { MinimumRunner = 5 } :
        project.Schema == 6 ? new(SeriesFormat,version,project,"") { MinimumRunner = 6 } :
            project.Schema == 7 ? new(ProgramFormat,version,project,"") { MinimumRunner = 7 } :
            project.Schema == 8 ? new(ExtensionFormat,version,project,"") { MinimumRunner = 8 } :
            project.Schema == 9 ? new(CompositeFormat,version,project,"") { MinimumRunner = 9 } :
            new(TimingFormat,version,project,"") { MinimumRunner = VisualReaderVersion };
    private readonly ScriptRelease? _script;
    public ScriptRelease Release => _script ?? throw new InvalidOperationException("当前运行包为可视化工程");
    internal VisualProject? Visual { get; }
    public string Name => Visual?.Name ?? Release.Name;
    public int Version { get; }
    internal string FormatName => Visual == null ? ScriptFormat(Release) : EnvelopeFor(Visual, Version).Format;
    internal static string ScriptFormat(ScriptRelease release) => release.Source.CSharp ? ManagedImage.Format : Format;
    internal bool UsesWorker => Visual == null || Visual.Blocks.Any(b => b.Kind == BlockKind.Script) ||
        Visual.DeviceRoles?.Any(r => r.Driver.Language == "JavaScript") == true;
    public string Digest { get; }
    // Identity of the exact published envelope, including the release version.
    public string PackageId { get; private set; } = "";
    internal const int MaximumBytes = 65_000_000;
    private RunPackage(VisualEnvelope file)
    {
        Visual = file.Project;
        if (Visual.Program != null) _environment=new();
        Operation = Visual.Operation;
        Stations = StationPlan.For(Visual);
        Version = file.Version;
        Digest = Visual.Digest();
        _designed = true;
    }

    private static string VisualChecksum(VisualProject project, int version) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(EnvelopeFor(project,version), VisualProject.Json)));

    public static string Publish(string directory, VisualProject project)
    {
        VisualRun.Check(project);
        return PublishChecked(directory, project, default);
    }

    // The caller has checked this exact snapshot. Always verify the serialized package separately.
    internal static string PublishChecked(string directory, VisualProject project, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        using var locker = File.Open(Path.Combine(directory, ".visual-publish"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var version = Directory.EnumerateFiles(directory, project.Name + "-v*.atepkg")
            .Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f)[(project.Name.Length + 2)..], out int n) ? n : 0)
            .DefaultIfEmpty().Max() + 1;
        string path = Path.Combine(directory, $"{project.Name}-v{version}.atepkg");
        var release = EnvelopeFor(project,version) with { Checksum = VisualChecksum(project, version) };
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(release, VisualProject.Json));
            _ = Open(temp, token);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
        return path;
    }
    public OperatorPlan Operation { get; }
    public StationPlan Stations { get; private set; }

    private EnvironmentServiceFactory[] _services=[];
    public RunPackage WithEnvironmentServices(params EnvironmentServiceFactory[] factories)
    {
        if(Visual?.Program==null || factories.Length>32 || factories.Any(f=>f==null))
            throw new ArgumentException("需要可视化测试程序及最多 32 个服务");
        var bound=(RunPackage)MemberwiseClone();
        bound._services=factories.ToArray();
        bound._environment=new(bound._services);
        return bound;
    }

    public RunPackage WithStations(StationProfile? profile)
    {
        var bound = (RunPackage)MemberwiseClone();
        if(Visual?.Program!=null) bound._environment=new(_services);
        bound.Stations = new(Operation, Visual, _script?.Source.DevicePlan(), profile);
        return bound;
    }
    private readonly bool _designed;
    private RunPackage(ScriptRelease release, LabPlan? plan)
    {
        _script = release;
        Version = release.Version;
        Digest = release.Digest;
        _designed = plan?.Operator != null;
        Operation = plan?.Operator ?? OperatorPlan.Default;
        Stations = new(Operation, null, release.Source.DevicePlan(), null);
    }

    internal static string Checksum(ScriptRelease release) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Format = ScriptFormat(release), Release = release })));

    public static RunPackage Open(string path) => Open(path, default);

    private static RunPackage Open(string path, CancellationToken token) => Open(path, out _, token);

    internal static RunPackage Open(string path, out byte[] bytes, CancellationToken token = default)
    {
        bytes = ReadSnapshot(path, MaximumBytes, token);
        return FromSnapshot(bytes, token);
    }

    internal static byte[] ReadSnapshot(string path, int maximumBytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        if (stream.Length < 1 || stream.Length > maximumBytes) throw new InvalidDataException("运行包大小无效。");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("读取期间运行包大小发生变化。");
        token.ThrowIfCancellationRequested();
        return bytes;
    }

    internal static RunPackage FromSnapshot(ReadOnlyMemory<byte> bytes, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length is < 1 or > MaximumBytes) throw new InvalidDataException("运行包大小无效。");
        var package = Parse(bytes, token);
        package.PackageId = Convert.ToHexString(SHA256.HashData(bytes.Span));
        return package;
    }

    private static RunPackage Parse(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        using var json = JsonDocument.Parse(bytes, new() { MaxDepth = VisualProject.Json.MaxDepth });
        var format = PackageFormat.Read(json.RootElement);
        if (format == PackageFormat.Gui)
        {
            PackageFormat.CheckGuiSize(bytes.Length);
            throw new GuiPackageUnsupportedException();
        }
        if (format is VisualFormat or ComposedFormat or DeviceFormat or InstrumentFormat or CustomDeviceFormat or SeriesFormat or ProgramFormat or ExtensionFormat or CompositeFormat or TimingFormat)
        {
            var visual = json.RootElement.Deserialize<VisualEnvelope>(VisualProject.Json)!;
            if (visual.Project != null && bytes.Length > visual.Project.MaximumBytes + 1_000_000) throw new InvalidDataException("运行包大小无效");
            if (visual.Project == null || visual.Format != EnvelopeFor(visual.Project,visual.Version).Format ||
                visual.MinimumRunner != EnvelopeFor(visual.Project,visual.Version).MinimumRunner)
                throw new InvalidDataException("运行包格式与工程版本或最低 Runner 版本不匹配");
            if (visual.Version < 1 || visual.Checksum != VisualChecksum(visual.Project, visual.Version))
                throw new InvalidDataException("可视化运行包摘要或版本无效");
            VisualRun.Check(visual.Project, token);
            return new(visual);
        }
        if (format is not (Format or ManagedImage.Format)) throw new InvalidDataException("运行包格式或版本不受支持。");
        if (bytes.Length > 5_000_000) throw new InvalidDataException("脚本运行包过大");
        var file = json.RootElement.Deserialize<Envelope>(Strict);
        if (file == null || file.Format != format) throw new InvalidDataException("运行包格式或版本不受支持。");
        var r = file.Release;
        if (r is not { Name: not null, Version: > 0, Source: { Driver: not null, Items: not null, Flow: not null } } ||
            file.Format != ScriptFormat(r) || r.Digest != r.Source.Digest() || file.Checksum != Checksum(r))
            throw new InvalidDataException("运行包内容或摘要不一致。");
        ScriptRelease.ValidName(r.Name);
        r.Source.CheckSize();
        r.VerifyImage();
        var plan = r.Source.Lab == null ? null : LabPlan.Parse(r.Source.Lab);
        if (!r.Source.CSharp) _ = new ModuleGraph(r.Source);
        return new(r, plan);
    }

    public void ValidateInputs(StationInput[] inputs)
    {
        Stations.Validate(inputs, Operation.Prefix);
        if (Visual?.RequiredSerial is { Length: > 0 } serial && inputs[0].Serial != serial)
            throw new ArgumentException("序列号与本包冻结的试验记录不一致。");
    }

    internal Task<BatchResult> DebugAsync(string storage, StationInput input, PublishedDebug debug,
        Func<NodeEvent, CancellationToken, Task> observe, CancellationToken token)
    {
        if (Visual == null || Visual.HasPanel || !Stations.Ids.Contains(input.Id) || debug.PackageId != PackageId ||
            debug.Batch == Guid.Empty || debug.DebugId == Guid.Empty || Operation.Unique || Operation.Review ||
            !Operation.Checks.IsEmpty || Visual.HasInspectionPlan)
            throw new InvalidOperationException("运行包或工位不支持单工位调试。");
        RunData.ValidateSerials([input], Operation.Prefix);
        return VisualRun.Execute(storage, Visual, [input], token, Version, observe:observe,
            stationsPlan:Stations, debug:debug);
    }

    public Task<BatchResult> RunAsync(string storage, StationInput[] inputs, CancellationToken token,
        Action<SimpleSharp.TestEngine.TestRunResult>? completed = null, IReadOnlyList<string>? confirmed = null,
        Action<NodeEvent>? reading = null, Action? admitted = null) =>
        RunSelectedAsync(storage, inputs, token, completed, confirmed, reading, admitted, null);

    internal Task<BatchResult> RunSelectedAsync(string storage, StationInput[] inputs, CancellationToken token,
        Action<SimpleSharp.TestEngine.TestRunResult>? completed, IReadOnlyList<string>? confirmed,
        Action<NodeEvent>? reading, Action? admitted, ExecutionSelection? selection)
    {
        var snapshot = inputs.ToArray();
        ValidateInputs(snapshot);
        var checks = confirmed?.ToArray() ?? [];
        if (!checks.SequenceEqual(Operation.Checks))
            throw new InvalidOperationException("必须按操作台流程逐项确认后再启动。");
        Task<BatchResult> Execute() => RunAdmitted(storage, snapshot, token, completed, checks, reading, admitted, selection);
        return DataFiles.DataExport.Finish(Stations.Independent ? Stations.Dispatch(snapshot[0], token, Execute) : Execute());
    }

    private async Task<BatchResult> RunAdmitted(string storage, StationInput[] snapshot, CancellationToken token,
        Action<SimpleSharp.TestEngine.TestRunResult>? completed, string[] checks, Action<NodeEvent>? reading, Action? admitted, ExecutionSelection? selection)
    {
        token.ThrowIfCancellationRequested();
        using var capacity = DataFiles.StorageBudget.Original(storage, snapshot.Length, token);
        return await ExecutePrepared(storage, snapshot, token, completed, reading, () =>
        {
            OperatorAdmission? prepared = null;
            if (_designed)
            {
                prepared = new(Guid.NewGuid(), DateTimeOffset.UtcNow, Name, Version, Digest, snapshot, checks);
                if (Operation.Unique) prepared.Reserve(storage);
            }
            admitted?.Invoke();
            return prepared;
        }, selection:selection);
    }

    // Hosted runs assign the batch only after acquiring an execution slot. The
    // callback returns after the durable intent and serial reservation agree.
    internal Task<BatchResult> ExecutePrepared(string storage, StationInput[] snapshot, CancellationToken token,
        Action<SimpleSharp.TestEngine.TestRunResult>? completed, Action<NodeEvent>? reading, Func<OperatorAdmission?> admit,
        Action<string, Guid>? registered = null, ExecutionSelection? selection = null)
    {
        token.ThrowIfCancellationRequested();
        if (selection != null) selection.Validate(Visual ?? throw new InvalidOperationException("请选择可视化工程。"));
        var approved = Visual == null ? null : Components.ExtensionStore.Verify(Visual);
        var panel = Visual == null ? null : Components.GuiAutomationHost.Current.PreparePanel(Visual, Stations, snapshot);
        var devices = Visual?.DeviceRoles == null ? null : DeviceExecution.Prepare(Visual, Stations, snapshot, selection);
        if (devices != null) return RunDevices();
        async Task<BatchResult> RunDevices()
        {
            using var reservation = _environment==null?new BenchReservation(Stations, snapshot, roles:selection is { Partial:true } ? selection.ActiveRoles : null):null;
            token.ThrowIfCancellationRequested();
            return await VisualRun.Execute(storage, Visual!, snapshot, token, Version, completed, admission: admit(),
                reading: reading, approved: approved, stationsPlan: Stations, devices: devices, registered: registered,
                packageId: PackageId, preparedPanel: panel,environment:_environment,selection:selection).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        var admission = admit();
        if (Visual != null) return VisualRun.Execute(storage, Visual, snapshot, token, Version, completed,
            admission: admission, reading: reading, approved: approved, stationsPlan: Stations, registered:registered, packageId:PackageId,environment:_environment,selection:selection);
        return ScriptBench.ExecuteAsync(storage, Release.Source, snapshot, Release, token,
            completed ?? (_ => { }), Release.Name, admission: admission, stationsPlan: Stations, registered:registered,
            packageId: Release.Managed == null ? null : PackageId);
    }
}
