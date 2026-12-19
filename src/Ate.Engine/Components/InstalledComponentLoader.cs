using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;

namespace Ate.Components;

internal sealed record InstalledComponentFile(long Length, string Digest);

// Only host-registered files and shared assemblies participate in resolution.
internal static class InstalledComponentLoader
{
    private const int FileLimit = 32 * 1024 * 1024;

    internal static AssemblyLoadContext Open(string root, string directory, string manifestName,
        IReadOnlyDictionary<string, InstalledComponentFile> files, IReadOnlyDictionary<string, string> pins,
        IReadOnlyList<Assembly> sharedAssemblies)
    {
        if (!files.Keys.Append(manifestName).ToHashSet(StringComparer.Ordinal)
            .SetEquals(Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName)!))
            throw new InvalidDataException("已安装的组件文件集合与清单不一致。");

        var shared = VerifyShared(root, pins, sharedAssemblies);
        var images = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, entry) in files)
        {
            var bytes = ReadFile(Path.Combine(directory, name), FileLimit);
            if (entry == null || bytes.LongLength != entry.Length || Digest(bytes) != entry.Digest)
                throw new InvalidDataException("已安装的组件文件或摘要与清单不一致。");
            if (name.EndsWith(".dll", StringComparison.Ordinal))
                images.Add(Path.GetFileNameWithoutExtension(name), bytes);
        }

        return new ComponentLoadContext(images, shared);
    }

    private static Dictionary<string, Assembly> VerifyShared(string root,
        IReadOnlyDictionary<string, string> pins, IReadOnlyList<Assembly> assemblies)
    {
        if (pins == null || !assemblies.Select(a => a.GetName().Name!).ToHashSet(StringComparer.Ordinal).SetEquals(pins.Keys))
            throw new InvalidDataException("组件声明的共享程序集与宿主契约不一致。");
        foreach (var assembly in assemblies)
        {
            var name = assembly.GetName().Name!;
            if (Path.GetDirectoryName(assembly.Location) != Path.TrimEndingDirectorySeparator(root) ||
                Digest(ReadFile(assembly.Location, FileLimit)) != pins[name])
                throw new InvalidDataException("组件所需的共享程序集与当前宿主不匹配。");
        }
        return assemblies.ToDictionary(a => a.GetName().Name!, StringComparer.OrdinalIgnoreCase);
    }

    // A domain module may import the explicit host API and the .NET framework only.
    internal static AssemblyLoadContext ModuleContext(params Assembly[] shared) =>
        new ComponentLoadContext([], shared.ToDictionary(a => a.GetName().Name!, StringComparer.OrdinalIgnoreCase));

    internal static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static byte[] ReadFile(string path, int limit)
    {
        CheckAttributes(path, 0);
        return RunPackage.ReadSnapshot(path, limit, CancellationToken.None);
    }

    internal static void CheckAttributes(string path, FileAttributes required)
    {
        const FileAttributes checkedAttributes = FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device;
        if ((File.GetAttributes(path) & checkedAttributes) != required)
            throw new InvalidDataException("组件路径的文件类型不符合安装要求。");
    }

    private sealed class ComponentLoadContext(Dictionary<string, byte[]> images, Dictionary<string, Assembly> shared)
        : AssemblyLoadContext(isCollectible: true)
    {
        private static readonly string Framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        private static readonly HashSet<string> FrameworkAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(path => Path.GetDirectoryName(path) == Framework).Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)!;

        protected override Assembly? Load(AssemblyName name)
        {
            if (shared.TryGetValue(name.Name!, out var assembly)) return assembly;
            if (images.TryGetValue(name.Name!, out var bytes)) return LoadFromStream(new MemoryStream(bytes, false));
            if (FrameworkAssemblies.Contains(name.Name!)) return null;
            throw new FileNotFoundException("Undeclared installed component dependency.");
        }
    }
}
