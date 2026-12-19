using System.Security.Cryptography;
using System.Text.Json;
using Ate.Visual;

namespace Ate.Components;

// The store is installed by the host, independently of project and library files.
// Browsing, opening a package and checking it never create an assembly load context.
public static class ExtensionStore
{
    private const int MaxModuleBytes = 16_000_000;
    private const int MaxManifestBytes = 2_000_000;
    private const string Format = "ATE.NET/Extension/1";
    private sealed record Manifest(string Format,LibraryPin Module,ExtensionDeclaration Contract);

    // Used by an extension's trusted build/staging application. It is never called on project input.
    public static LibraryPin Stage(IAteExtension implementation,string directory)
    {
        var declaration = implementation.Declaration;
        var image = Read(implementation.GetType().Assembly.Location,MaxModuleBytes);
        var pin = new LibraryPin(declaration.Id,declaration.Version,Convert.ToHexString(SHA256.HashData(image)));
        pin.Check();
        var manifest = LibraryFile.Encode(new Manifest(Format,pin,declaration));
        if (manifest.Length > MaxManifestBytes) throw new InvalidDataException("扩展登记清单过大");
        Directory.CreateDirectory(directory);
        void Write(string suffix,byte[] data)
        {
            string path = Path.Combine(directory,pin.Digest+suffix);
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return;
            using var file = File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            file.Write(data);
        }
        Write(".dll",image);
        Write(".ateext",manifest);
        return pin;
    }

    private static byte[] Read(string path,int maximum)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 || stream.Length > maximum) throw new InvalidDataException("扩展文件大小无效");
        var buffer = new byte[(int)stream.Length];
        stream.ReadExactly(buffer);
        return buffer;
    }

    internal sealed record Installed(ExtensionDeclaration Contract,byte[] Image)
    {
        internal ExtensionAlgorithm Resolve(ManagedCall call)
        {
            var found = Contract.Algorithms.Where(a => a?.Key == call.Algorithm && a.Version == call.Version).ToArray();
            if (found.Length != 1) throw new InvalidDataException("算法缺失、版本不匹配或重复登记");
            return found[0];
        }
    }

    internal static string Root => AppContext.GetData("Ate.ExtensionRoot") as string ??
        Path.Combine(AppContext.BaseDirectory,"extensions");

    internal static Installed Load(LibraryPin module)
    {
        module.Check();
        // An uppercase SHA-256 value is the only filename stem. No CLR or path input from a package.
        string path = Path.Combine(Root,module.Digest);
        if (!File.Exists(path + ".ateext")) throw new InvalidDataException("未登记所需扩展，请核对安装版本与摘要");
        var registration = JsonSerializer.Deserialize<Manifest>(Read(path + ".ateext",MaxManifestBytes),VisualProject.Json);
        if (registration is not { Format:Format, Contract.Algorithms.Length:>=1 and <=128 } ||
            registration.Module != module || registration.Contract.Id != module.Id || registration.Contract.Version != module.Version)
            throw new InvalidDataException("扩展登记标识、版本或摘要不符");
        if (!File.Exists(path + ".dll")) throw new InvalidDataException("扩展已登记，缺少程序集");
        var bytes = Read(path + ".dll",MaxModuleBytes);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != module.Digest)
            throw new InvalidDataException("扩展程序集 SHA-256 摘要不符");
        DomainCatalog.Current.CheckRuntime(module,bytes);
        return new(registration.Contract,bytes);
    }

    internal static Dictionary<string,Installed> Verify(VisualProject project)
    {
        var result = new Dictionary<string,Installed>();
        if (project.Libraries == null) return result;
        var pins = new Dictionary<string,LibraryPin>();
        var disabled = project.DisabledSteps();
        long total = 0;
        foreach (var b in project.Blocks.Where(b => b.Component != null && !disabled.Contains(b.Id)))
        {
            var node = project.ResolveComponent(b.Component!);
            if (node.Managed is not { } call) continue;
            try
            {
                call.Check(node);
                if (!pins.TryAdd(call.Module.Id,call.Module) && pins[call.Module.Id] != call.Module)
                    throw new InvalidDataException($"与已使用的 {pins[call.Module.Id]} 版本或摘要冲突");
                if (!result.TryGetValue(call.Module.Id,out var installed))
                {
                    if (result.Count >= 16) throw new InvalidDataException("工程最多使用 16 个托管扩展");
                    result[call.Module.Id] = installed = Load(call.Module);
                    total += installed.Image.Length;
                    if (total > 64_000_000) throw new InvalidDataException("工程扩展总大小超过 64 MB");
                }
                installed.Resolve(call).Check(node);
            }
            catch (Exception e) when (e is InvalidDataException or JsonException or UnauthorizedAccessException or IOException)
            {
                throw new InvalidDataException($"{b.Title} ({b.Id}) / {call} / {e.Message}",e);
            }
        }
        return result;
    }
}
