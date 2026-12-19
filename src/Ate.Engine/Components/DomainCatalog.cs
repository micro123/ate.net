using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Ate.Visual;

namespace Ate.Components;

// Installation metadata is independent of project files and the execution-time algorithm store.
// A library can be inspected and its public results reviewed even on a machine without its algorithms.
internal sealed class DomainCatalog
{
    private sealed record Index(string Format, string Host, Entry[] Libraries);
    private sealed record Entry(LibraryPin Pin, string Library, string? Viewer, string? Designer);
    internal sealed record Domain(LibraryPin Pin, ComponentLibrary Library, string? Viewer, string? Designer)
    {
        internal string Roles => "Runtime" + (Viewer == null ? "" : " · Viewer") + (Designer == null ? "" : " · Designer");
    }

    private readonly string _folder;
    private readonly Dictionary<string,Domain> _byId = new(StringComparer.Ordinal);
    internal IReadOnlyCollection<Domain> Installed => _byId.Values;
    internal string? Error { get; }
    internal static DomainCatalog Current { get; } = new(AppContext.BaseDirectory,
        Assembly.GetEntryAssembly()?.GetName().Name ?? "");

    internal DomainCatalog(string root, string host)
    {
        _folder = Path.Combine(root, "domains");
        if (!Directory.Exists(_folder)) return;
        try
        {
            InstalledComponentLoader.CheckAttributes(_folder, FileAttributes.Directory);
            var bytes = InstalledComponentLoader.ReadFile(Path.Combine(_folder,"installed.json"), 65536);
            var index = JsonSerializer.Deserialize<Index>(bytes, VisualProject.Json);
            if (index is not { Format:"ATE.NET/InstalledDomains/1", Libraries.Length: >=1 and <=32 } ||
                host is not ("Ate.Studio" or "Ate.Runner" or "Ate.Runner.Headless") || index.Host != host)
                throw new InvalidDataException("领域包索引与当前宿主不匹配");
            foreach (var item in index.Libraries)
            {
                if (item?.Pin == null || !IsDigest(item.Library) ||
                    item.Viewer != null && (host == "Ate.Runner.Headless" || !IsDigest(item.Viewer)) ||
                    item.Designer != null && (host != "Ate.Studio" || !IsDigest(item.Designer)))
                    throw new InvalidDataException("领域包的安装角色或摘要无效");
                item.Pin.Check();
                using var stream = new MemoryStream(Read(item.Library, ".atelib", LibraryFile.Maximum + 512), false);
                var library = LibraryFile.Read(stream);
                if (item.Pin != library.Pin() || !_byId.TryAdd(item.Pin.Id, new(item.Pin,library,item.Viewer,item.Designer)))
                    throw new InvalidDataException($"领域包 {item.Pin} 重复或内容改变");
            }
            foreach (var package in Installed) _ = References(package.Pin);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _byId.Clear();
            Error = "领域包安装无效，请检查安装版本。" + e.Message;
        }
    }

    private static bool IsDigest(string? value) => value is { Length:64 } && value.All(char.IsAsciiHexDigitUpper);

    private byte[] Read(string digest, string suffix, int limit)
    {
        var bytes = InstalledComponentLoader.ReadFile(Path.Combine(_folder,digest+suffix),limit);
        if (InstalledComponentLoader.Digest(bytes) != digest) throw new InvalidDataException("安装文件摘要不匹配");
        return bytes;
    }

    // Inspect CLR metadata without resolving a desktop assembly or running its entry point.
    private static void CheckRole(byte[] image, string role)
    {
        using var reader = new PEReader(new MemoryStream(image,false));
        if (!reader.HasMetadata) throw new InvalidDataException("领域模块缺少托管元数据");
        var metadata = reader.GetMetadataReader();
        bool declares = false;
        var interfaces = metadata.TypeDefinitions.SelectMany(h => metadata.GetTypeDefinition(h).GetInterfaceImplementations());
        foreach (var implementation in interfaces)
        {
            var contract = metadata.GetInterfaceImplementation(implementation).Interface;
            if (contract.Kind != HandleKind.TypeReference) continue;
            var type = metadata.GetTypeReference((TypeReferenceHandle)contract);
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference) continue;
            var assembly = metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope);
            var name = metadata.GetString(type.Name);
            var api = (metadata.GetString(assembly.Name),metadata.GetString(type.Namespace),name);
            if (api is not (("Ate.Engine","Ate.Components",nameof(IAteExtension)) or
                            ("Ate.Controls","Ate.Controls","IDomainViewer" or "IDomainDesigner"))) continue;
            if (name != role) throw new InvalidDataException($"领域模块需要独立实现 {role}，发现 {name}");
            declares = true;
        }
        if (!declares) throw new InvalidDataException($"领域模块未实现 {role} 契约");
        if (role == nameof(IAteExtension) && metadata.AssemblyReferences
            .Select(h => metadata.GetString(metadata.GetAssemblyReference(h).Name))
            .Any(name => name is "Ate.Controls" or "Ate.Studio" or "Ate.Runner" ||
                name.StartsWith("SimpleSharp.Gui",StringComparison.Ordinal)))
            throw new InvalidDataException("Runtime 模块不能依赖桌面程序集");
    }

    internal void CheckRuntime(LibraryPin module, byte[] image)
    {
        // Legacy stand-alone registrations have their own contract. Enforce the new role on domain modules.
        if (Error == null && !Installed.Any(d => d.Library.Nodes.Any(n => n.Managed?.Module == module))) return;
        try { CheckRole(image,nameof(IAteExtension)); }
        catch (BadImageFormatException e) { throw new InvalidDataException("运行模块元数据无效",e); }
    }

    internal byte[] ReadDesktop(string digest, string role)
    {
        if (!Installed.Any(d => role == "IDomainViewer" && d.Viewer == digest ||
                                role == "IDomainDesigner" && d.Designer == digest))
            throw new InvalidDataException("未登记桌面模块");
        InstalledComponentLoader.CheckAttributes(_folder, FileAttributes.Directory);
        var image = Read(digest, ".dll", 16_000_000);
        CheckRole(image,role);
        return image;
    }

    internal Domain? Find(LibraryPin pin) => _byId.TryGetValue(pin.Id,out var d) && d.Pin == pin ? d : null;

    // Select the full pinned dependency closure, preserving the root selection for Studio.
    internal ComponentLibrary[] References(LibraryPin root)
    {
        var result = new Dictionary<string,LockedLibrary>();
        void Add(LibraryPin pin)
        {
            var item = Find(pin) ?? throw new InvalidDataException($"未安装精确依赖 {pin}");
            if (result.TryAdd(pin.Id, new(pin,item.Library)))
                foreach (var dependency in item.Library.Dependencies) Add(dependency);
        }
        Add(root);
        LibraryReferences.Check([..result.Values]);
        return result.Values.Select(x => x.Content).ToArray();
    }

    internal static int ListCommand()
    {
        try
        {
            var catalog = Current;
            if (catalog.Error != null) throw new InvalidDataException(catalog.Error);
            var verified = new Dictionary<LibraryPin, ExtensionStore.Installed>();
            var desktop = new HashSet<(string,string)>();
            foreach (var domain in catalog.Installed)
            {
                foreach (var node in domain.Library.Nodes)
                {
                    if (node.Managed is not { } call) continue;
                    if (!verified.TryGetValue(call.Module,out var module))
                        verified[call.Module] = module = ExtensionStore.Load(call.Module);
                    module.Resolve(call).Check(node);
                }
                if (domain.Viewer is { } viewer && desktop.Add((viewer,"IDomainViewer")))
                    catalog.ReadDesktop(viewer,"IDomainViewer");
                if (domain.Designer is { } editor && desktop.Add((editor,"IDomainDesigner")))
                    catalog.ReadDesktop(editor,"IDomainDesigner");
                Console.WriteLine($"{domain.Pin}  {domain.Library.Title}  {domain.Roles}  {domain.Pin.Digest}");
            }
            if (catalog.Installed.Count == 0) Console.WriteLine("未安装领域包");
            return 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }
}
