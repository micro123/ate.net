using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Scripts;

public sealed record ScriptRelease(string Name, int Version, ScriptProject Source, string Digest)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal ManagedImage? Managed { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? ImageHash { get; init; }

    internal void VerifyImage()
    {
        if (Source.CSharp != (Managed != null) || ImageHash != (Managed == null ? null :
            ManagedContract.Hash(JsonSerializer.SerializeToUtf8Bytes(Managed))))
            throw new InvalidDataException("工程语言、编译输出或编译清单摘要不符。");
        Managed?.Verify(Source);
    }

    public static string ValidName(string name)
    {
        if (name.Length is 0 or > 48 || name.Any(c => !char.IsLetterOrDigit(c) && c is not '-' and not '_'))
            throw new InvalidDataException("工程名仅支持字母、数字、中文、下划线和短横线，最长 48 字。");
        return name;
    }

    internal static string Folder(string storage, string name) => Path.Combine(storage, "published", ValidName(name));
    public static ScriptRelease? Latest(string storage, string name)
    {
        string folder = Folder(storage, name);
        if (!Directory.Exists(folder)) return null;
        var files = Directory.GetFiles(folder, "*.json").Order(StringComparer.Ordinal).ToArray();
        if (files.Length == 0) return null;
        return At(storage, name, files.Length);
    }

    public static ScriptRelease At(string storage, string name, int version)
    {
        if (version < 1) throw new InvalidDataException("无效版本。");
        var file = Path.Combine(Folder(storage, name), $"{version:D8}.json");
        if (new FileInfo(file).Length > 5_000_000) throw new InvalidDataException("发布文件过大。");
        var release = JsonSerializer.Deserialize<ScriptRelease>(File.ReadAllBytes(file));
        if (release?.Source == null || release.Version != version || Path.GetFileName(file) != $"{release.Version:D8}.json" ||
            release.Name != name || release.Digest != release.Source.Digest()) throw new InvalidDataException("脚本版本或源码摘要不一致。");
        release.Source.CheckSize();
        release.VerifyImage();
        return release;
    }

}
