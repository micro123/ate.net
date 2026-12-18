namespace Ate;

// Runner and local history readers must agree on links even before the first batch
// has created the data directory. Keep locks outside the history directory.
internal static class RunnerPaths
{
    internal static string Canonical(string path) => Canonical(path, 0);

    private static string Canonical(string path, int depth)
    {
        if (depth > 64) throw new IOException("数据目录链接嵌套过深。");
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full)!;
        string current = root;
        foreach (string name in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, name);
            var info = new DirectoryInfo(current);
            if (info.LinkTarget != null)
            {
                var target = info.ResolveLinkTarget(true);
                if (target is not { Exists: true }) throw new IOException("数据目录链接目标无效。");
                current = Canonical(target.FullName, depth + 1);
            }
            if (File.Exists(current)) throw new IOException("数据目录不能是文件。");
        }
        if (current == root) throw new IOException("请使用独立的数据目录。");
        return Path.TrimEndingDirectorySeparator(current);
    }

    internal static string State(string storage) => Canonical(storage) + ".runner";

    internal static FileStream Exclusive(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal static string Writing(string state, Guid id) => Path.Combine(state, "writing", id.ToString("N"));

    internal static FileStream BatchLock(string state, Guid id)
    {
        try { return Exclusive(Path.Combine(state, "locks", id.ToString("N"))); }
        catch (IOException e) { throw new BatchBusyException(e); }
    }
}

internal sealed class BatchBusyException(Exception? inner = null) : IOException("该批次正在处理，请稍后读取。", inner);
