using System.Text.Json;

namespace Ate.Scripts;

internal static class Publisher
{
    public static string Export(string storage, string name, int version, string destination)
    {
        var release = ScriptRelease.At(storage, name, version);
        var package = new RunPackage.Envelope(RunPackage.Format, release, RunPackage.Checksum(release));
        string path = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(path), ".atepkg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .atepkg 文件。");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(package));
            if (RunPackage.Open(temp).Release != release) throw new InvalidDataException("导出校验失败。");
            File.Move(temp, path, false);
            return path;
        }
        finally { File.Delete(temp); }
    }

    public static ScriptRelease Publish(string storage, string name, int expectedVersion, ScriptProject source, CancellationToken token)
    {
        string folder = ScriptRelease.Folder(storage, name);
        Directory.CreateDirectory(folder);
        using var lease = File.Open(Path.Combine(folder, ".publish"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if ((ScriptRelease.Latest(storage, name)?.Version ?? 0) != expectedVersion)
            throw new InvalidOperationException("已有新版本，请重新打开工程。");
        Parallel.ForEach(new[] { "A", "B", "C", "D" }, new ParallelOptions { CancellationToken = token },
            station => ScriptBench.Check(source, station, "SIM-" + station, token));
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
