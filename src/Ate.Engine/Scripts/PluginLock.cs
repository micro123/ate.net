using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Ate.Scripts;

// The three names correspond to isolated JS interpreters, not OS privileges.
public sealed record PluginManifest(string Id, string Version, string Entry, string Roles, string Requires, ProjectFiles Files)
{
    internal static bool ValidId(string id) => id != null && Regex.IsMatch(id, @"\A[a-z][a-z0-9-]{0,31}\z");
    internal static bool ValidVersion(string value) => value != null &&
        Regex.IsMatch(value, @"\A(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z");

    internal static string[] CheckRoles(string roles)
    {
        var names = roles?.Split(',') ?? [];
        if (names.Length == 0 || names.Any(r => r is not ("driver" or "items" or "flow")) ||
            names.Distinct().Count() != names.Length) throw new InvalidDataException("插件权限仅支持 driver、items、flow，不能重复。");
        return names;
    }

    internal Dictionary<string,string> Requirements()
    {
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        if (Requires == "") return result;
        if (Requires is not { Length: > 0 and <= 512 }) throw new InvalidDataException($"插件 {Id} 依赖无效。");
        foreach (string name in Requires.Split(','))
        {
            string[] parts = name.Split('@');
            if (parts.Length != 2 || !ValidId(parts[0]) || !ValidVersion(parts[1]) || !result.TryAdd(parts[0], parts[1]))
                throw new InvalidDataException($"插件 {Id} 需要不重复的精确版本依赖 id@主.次.修订。");
        }
        return result;
    }

    internal void Validate()
    {
        if (!ValidId(Id) || !ValidVersion(Version) || Files == null || Files.Count > 12 ||
            Entry == null || !Entry.EndsWith(".js", StringComparison.Ordinal) || Files.IndexOf(Entry) < 0)
            throw new InvalidDataException("插件标识、版本、入口或文件数量无效。");
        CheckRoles(Roles);
        Requirements();
        foreach (var file in Files.Files)
            if (file.Path.EndsWith(".cs", StringComparison.Ordinal))
                throw new InvalidDataException("JavaScript 插件不支持托管源文件。");
            else if (System.Text.Encoding.UTF8.GetByteCount(file.Text) > 65536)
                throw new InvalidDataException($"插件 {Id}/{file.Path} 超过 64 KiB。");
    }
}

public sealed record PluginPackage(string Format, PluginManifest Plugin, string Checksum)
{
    internal const string Current = "ATE.NET/Plugin/2";
    internal const int MaxBytes = 160 * 1024;
    internal static PluginPackage Seal(PluginManifest plugin)
    {
        var package = new PluginPackage(Current, plugin, Hash(new { Format = Current, Plugin = plugin }));
        package.Validate();
        return package;
    }
    internal static string Hash<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal void Validate()
    {
        if (Format != Current || Plugin == null) throw new InvalidDataException("不支持的插件格式。");
        if (Checksum != Hash(new { Format, Plugin })) throw new InvalidDataException("插件摘要不一致。");
        Plugin.Validate();
        if (JsonSerializer.SerializeToUtf8Bytes(this).Length > MaxBytes) throw new InvalidDataException("插件包超过 160 KiB。");
    }
}

public sealed record InstalledPlugin(PluginPackage Package, string Grant)
{
    [JsonIgnore] public PluginManifest Plugin => Package.Plugin;
    internal string PathFor(string path) => $"plugin:{Plugin.Id}/{path}";
    internal string Label() => $"{Plugin.Id}  {Plugin.Version}    [{Grant}]    {Package.Checksum[..12]}";
}

// A project owns all source bytes. No search paths, mutable global registry or network resolution.
public sealed class PluginLock : IEquatable<PluginLock>
{
    internal const string FileName = "ate.plugins.lock";
    internal const int MaxBytes = 256 * 1024;
    private readonly InstalledPlugin[] _entries;
    private readonly Dictionary<string,InstalledPlugin> _byId = new(StringComparer.Ordinal);
    public InstalledPlugin[] Entries => _entries.ToArray();

    [JsonConstructor]
    public PluginLock(InstalledPlugin[] entries)
    {
        if (entries is not { Length: > 0 and <= 12 }) throw new InvalidDataException("插件数量应为 1 至 12。");
        _entries = entries.ToArray();
        foreach (var item in _entries)
        {
            if (item?.Package == null) throw new InvalidDataException("插件项无效。");
            item.Package.Validate();
            if (!_byId.TryAdd(item.Plugin.Id, item)) throw new InvalidDataException($"插件重复 {item.Plugin.Id}。");
            if (PluginManifest.CheckRoles(item.Grant).Except(item.Plugin.Roles.Split(',')).Any())
                throw new InvalidDataException($"插件 {item.Plugin.Id} 未声明该授权。");
        }

        var visiting = new HashSet<string>();
        var visited = new HashSet<string>();
        void Validate(InstalledPlugin item)
        {
            var id = item.Plugin.Id;
            if (visited.Contains(id)) return;
            if (!visiting.Add(id)) throw new InvalidDataException($"插件循环依赖 {id}。");
            foreach (var (name, version) in item.Plugin.Requirements())
            {
                var other = Get(name);
                if (other.Plugin.Version != version)
                    throw new InvalidDataException($"插件版本冲突，{id} 需要 {name}@{version}，当前 {other.Plugin.Version}。");
                if (item.Grant.Split(',').Except(other.Grant.Split(',')).Any())
                    throw new InvalidDataException($"依赖 {name} 未授权 {id} 所需的入口。");
                Validate(other);
            }
            visiting.Remove(id);
            visited.Add(id);
        }
        foreach (var item in _entries) Validate(item);
        if (_entries.Sum(p => p.Plugin.Files.Count) > 48 || JsonSerializer.SerializeToUtf8Bytes(this).Length > MaxBytes)
            throw new InvalidDataException("插件锁超过 48 个文件或 256 KiB。");
    }

    internal InstalledPlugin Get(string id) => _byId.TryGetValue(id, out var item) ? item :
        throw new InvalidDataException($"缺少依赖插件 {id}。");
    internal static string? Owner(string path) => path.StartsWith("plugin:", StringComparison.Ordinal)
        ? path[7..path.IndexOf('/')] : null;

    internal static PluginLock Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException("插件锁超过 256 KiB。");
        return JsonSerializer.Deserialize<PluginLock>(stream, RunPackage.Strict) ?? throw new InvalidDataException("无效的插件锁。");
    }

    public bool Equals(PluginLock? other) => ReferenceEquals(this, other) ||
        other != null && _entries.AsSpan().SequenceEqual(other._entries);
    public override bool Equals(object? other) => Equals(other as PluginLock);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in _entries) hash.Add(item);
        return hash.ToHashCode();
    }
}
