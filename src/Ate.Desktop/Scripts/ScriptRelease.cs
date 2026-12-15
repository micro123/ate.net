using System.Text.Json;

namespace Ate.Scripts;

public sealed record ScriptRelease(string Name, int Version, ScriptProject Source, string Digest)
{
    public static string ValidName(string name)
    {
        if (name.Length is 0 or > 48 || name.Any(c => !char.IsLetterOrDigit(c) && c is not '-' and not '_'))
            throw new InvalidDataException("工程名仅支持字母、数字、中文、下划线和短横线，最长 48 字。");
        return name;
    }

    private static string Folder(string storage, string name) => Path.Combine(storage, "published", ValidName(name));
    public static ScriptRelease? Latest(string storage, string name)
    {
        string folder = Folder(storage, name);
        if (!Directory.Exists(folder)) return null;
        var files = Directory.GetFiles(folder, "*.json").Order(StringComparer.Ordinal).ToArray();
        if (files.Length == 0) return null;
        var file = files[^1];
        if (new FileInfo(file).Length > 2_000_000) throw new InvalidDataException("发布文件过大。");
        var release = JsonSerializer.Deserialize<ScriptRelease>(File.ReadAllBytes(file));
        if (release?.Source == null || release.Version != files.Length || Path.GetFileName(file) != $"{release.Version:D8}.json" ||
            release.Name != name || release.Digest != release.Source.Digest()) throw new InvalidDataException("脚本版本或源码摘要不一致。");
        release.Source.CheckSize();
        return release;
    }

    public static ScriptRelease Publish(string storage, string name, int expectedVersion, ScriptProject source, CancellationToken token)
    {
        string folder = Folder(storage, name);
        Directory.CreateDirectory(folder);
        using var lease = File.Open(Path.Combine(folder, ".publish"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if ((Latest(storage, name)?.Version ?? 0) != expectedVersion)
            throw new InvalidOperationException("已有新版本，请重新打开工程。");
        foreach (string station in new[] { "A", "B", "C", "D" })
            ScriptBench.Check(source, station, "SIM-" + station, token);
        var release = new ScriptRelease(name, expectedVersion + 1, source, source.Digest());
        string file = Path.Combine(folder, $"{release.Version:D8}.json");
        string temp = file + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(release));
            token.ThrowIfCancellationRequested();
            File.Move(temp, file);
        }
        finally { File.Delete(temp); }
        return release;
    }
}
