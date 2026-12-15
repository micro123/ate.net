using System.Text;
using System.Text.Json;

namespace Ate.Scripts;

// Authoring, migration and lock changes live in Studio. Runner only verifies frozen entries.
internal static class PluginCatalog
{
    internal sealed record Descriptor(string Id, string Version, string Entry, string Roles, string Requires, string[] Files);
    internal sealed record Legacy(string Format, string Id, string Version, string Role, string Source, string Checksum);
    private const string LegacyFormat = "ATE.NET/Plugin/1";

    internal static PluginPackage Seal(PluginManifest plugin)
    {
        var package = new PluginPackage(PluginPackage.Current, plugin,
            PluginPackage.Hash(new { Format = PluginPackage.Current, Plugin = plugin }));
        package.Validate();
        return package;
    }

    internal static void Pack(string folder, string output)
    {
        if (!Path.GetExtension(output).Equals(".ateplugin", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("目标文件应为 .ateplugin。");
        string Load(string relative)
        {
            var path = ScriptProject.LocalPath(folder, relative);
            if (new FileInfo(path).Length > 65539) throw new InvalidDataException("插件文件过大。");
            return File.ReadAllText(path, new UTF8Encoding(false, true));
        }
        var spec = JsonSerializer.Deserialize<Descriptor>(Load("plugin.json"), RunPackage.Strict);
        if (spec?.Files is not { Length: > 0 and <= 12 } || spec.Files.Any(f => f == null || f == "plugin.json"))
            throw new InvalidDataException("请在 plugin.json 指定 1 至 12 个工程文件。");
        var files = new ProjectFiles(spec.Files.Select(f => new ProjectFile(f, Load(ProjectFiles.ValidateName(f)))).ToArray());
        var result = Seal(new(spec.Id, spec.Version, spec.Entry, spec.Roles, spec.Requires, files));
        var temporary = Path.GetFullPath(output) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(result));
            if (Inspect(temporary).Package != result) throw new InvalidDataException("插件打包校验失败。");
            File.Move(temporary, output);
        }
        finally { File.Delete(temporary); }
    }

    internal static (PluginPackage Package, bool Migrated) Inspect(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > PluginPackage.MaxBytes) throw new InvalidDataException("插件包大小无效。");
        using var doc = JsonDocument.Parse(stream, new() { MaxDepth = 12, AllowDuplicateProperties = false });
        var json = doc.RootElement;
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("Format", out var mode))
            throw new InvalidDataException("无效的插件文件。");
        if (mode.GetString() == LegacyFormat)
        {
            var old = json.Deserialize<Legacy>(RunPackage.Strict)!;
            if (old.Checksum != PluginPackage.Hash(new { old.Format, old.Id, old.Version, old.Role, old.Source }))
                throw new InvalidDataException("旧版插件摘要不一致。");
            if (PluginManifest.CheckRoles(old.Role).Length != 1) throw new InvalidDataException("旧版插件只能指定一个入口。");
            return (Seal(new(old.Id, old.Version, "index.js", old.Role, "", new([new("index.js", old.Source)]))), true);
        }
        if (mode.GetString() != PluginPackage.Current) throw new InvalidDataException("不支持的插件格式。");
        var current = json.Deserialize<PluginPackage>(RunPackage.Strict)!;
        current.Validate();
        return (current, false);
    }

    internal static ScriptProject Change(ScriptProject original, PluginPackage package, string? grant)
    {
        package.Validate();
        var entries = (original.Plugins?.Entries ?? []).ToList();
        int index = entries.FindIndex(e => e.Plugin.Id == package.Plugin.Id);
        if (grant == null)
        {
            if (index < 0 || entries[index].Package != package) throw new InvalidDataException("该插件已变化，请重新选择。");
            entries.RemoveAt(index);
        }
        else if (index < 0) entries.Add(new(package, grant));
        else
        {
            if (entries[index].Plugin.Version == package.Plugin.Version && entries[index].Package != package)
                throw new InvalidDataException("同一版本的插件摘要不同，请更新版本号。");
            entries[index] = new(package, grant);
        }
        var changed = original with { Plugins = entries.Count == 0 ? null : new([.. entries]) };
        _ = new ModuleGraph(changed);
        return changed;
    }
}
