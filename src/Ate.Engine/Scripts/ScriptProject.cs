using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ate.Scripts;

public sealed record ScriptProject(string Driver, string Items, string Flow,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Lab = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ProjectFiles? Extras = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PluginLock? Plugins = null)
{
    public static readonly IReadOnlyList<string> Names = Array.AsReadOnly(["driver.js", "items.js", "flow.js", "lab.json"]);
    public static readonly IReadOnlyList<string> ManagedNames = Array.AsReadOnly(["Meter.cs", "TestItems.cs", "LoadSweep.cs", "lab.json"]);
    internal const string ManagedManifest = "ate.csharp.json";
    private sealed record ProjectMarker(string Format);
    private static readonly ProjectMarker ManagedMarker = new("ATE.NET/CSharpProject/1");
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CSharp { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int FileCount => Names.Count + (Extras?.Count ?? 0);
    public string FileName(int index) => index < Names.Count ? (CSharp ? ManagedNames : Names)[index] : Extras![index - Names.Count].Path;
    public int Find(string path)
    {
        for (int i = 0; i < FileCount; i++) if (FileName(i) == path) return i;
        return -1;
    }
    public ScriptProject AddFile(string name, string text) =>
        this with { Extras = new([.. Extras?.Files ?? [], new(name, text)]) };
    public string Source(int index) => index switch
    {
        0 => Driver, 1 => Items, 2 => Flow, 3 => Lab ?? LabPlan.Blank.Text(),
        >= 4 when Extras != null => Extras[index - 4].Text, _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
    public ScriptProject WithSource(int index, string text) => index switch
    {
        0 => this with { Driver = text }, 1 => this with { Items = text }, 2 => this with { Flow = text }, 3 => this with { Lab = text },
        >= 4 when Extras != null => this with { Extras = Extras.Replace(index - 4, text) },
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    internal LabPlan? DevicePlan()
    {
        if (Lab == null) return null;
        var plan = LabPlan.Parse(Lab);
        // Adding a console alone to a three-file project must preserve exchange() semantics.
        return plan.Operator != null && plan.Routes.Length == 0 && (plan with { Operator = null }).Text() == LabPlan.Blank.Text()
            ? null : plan;
    }

    public string Digest() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));

    internal static ScriptProject Empty() => new("", "", "", LabPlan.Blank.Text());
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public void CheckSize()
    {
        if (CSharp && (Lab == null || Plugins != null))
            throw new InvalidDataException("C# 工程需要 lab.json，不能使用 JavaScript 插件。");
        int total = 0;
        for (int i = 0; i < FileCount; i++)
        {
            if (i == 3 && Lab == null) continue;
            int bytes = Utf8.GetByteCount(Source(i));
            if (bytes > 65536) throw new InvalidDataException($"{FileName(i)} 超过 64 KiB。");
            if (i >= Names.Count)
            {
                if (FileName(i).EndsWith(".cs", StringComparison.Ordinal) != CSharp)
                    throw new InvalidDataException(CSharp ? "C# 公共库仅支持 .cs 文件。" : "请在 C# 工程中添加 .cs 文件。");
                total += bytes;
            }
        }
        if (total > 384 * 1024) throw new InvalidDataException("附加文件合计超过 384 KiB。");
    }

    internal static string LocalPath(string folder, string relative)
    {
        string path = Path.GetFullPath(folder);
        foreach (string segment in relative.Split('/'))
        {
            path = Path.Combine(path, segment);
            if ((Directory.Exists(path) || File.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("工程内部不允许使用重定向路径 " + relative);
        }
        return path;
    }

    public static ScriptProject Read(string folder)
    {
        string Load(string name)
        {
            string file = LocalPath(folder, name);
            if (new FileInfo(file).Length > 65539) throw new InvalidDataException($"{name} 超过 64 KiB。");
            return File.ReadAllText(file, Utf8);
        }
        bool managed = File.Exists(LocalPath(folder, ManagedManifest));
        if (managed)
        {
            try
            {
                if (JsonSerializer.Deserialize<ProjectMarker>(Load(ManagedManifest), RunPackage.Strict) != ManagedMarker)
                    throw new InvalidDataException($"{ManagedManifest} 工程版本不受支持。");
            }
            catch (JsonException e) { throw new InvalidDataException($"{ManagedManifest} 工程标记无效。", e); }
            if (Names.Take(3).Any(n => File.Exists(LocalPath(folder, n))))
                throw new InvalidDataException("C# 工程不能混用 JavaScript 入口。");
        }
        var names = managed ? ManagedNames : Names;
        ProjectFiles? extra = null;
        if (File.Exists(LocalPath(folder, ProjectFiles.Manifest)))
        {
            var paths = JsonSerializer.Deserialize<string[]>(Load(ProjectFiles.Manifest));
            if (paths is not { Length: > 0 and <= 48 } || paths.Any(name => name == null))
                throw new InvalidDataException("附加文件清单无效。");
            extra = new(paths.Select(name => new ProjectFile(ProjectFiles.ValidateName(name, managed), Load(name))).ToArray());
        }
        string lockPath = LocalPath(folder, PluginLock.FileName);
        var project = new ScriptProject(Load(names[0]), Load(names[1]), Load(names[2]),
            File.Exists(LocalPath(folder, names[3])) ? Load(names[3]) : null, extra,
            File.Exists(lockPath) ? PluginLock.Read(lockPath) : null) { CSharp = managed };
        project.CheckSize();
        return project;
    }

    private Dictionary<string,string> DiskFiles()
    {
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        if (CSharp) result.Add(ManagedManifest, JsonSerializer.Serialize(ManagedMarker));
        for (int i = 0; i < FileCount; i++)
            if (i != 3 || Lab != null) result.Add(FileName(i), Source(i));
        if (Plugins != null) result.Add(PluginLock.FileName, JsonSerializer.Serialize(Plugins));
        if (Extras != null)
            result.Add(ProjectFiles.Manifest, JsonSerializer.Serialize(Extras.Files.Select(f => f.Path).ToArray()));
        return result;
    }

    public void Create(string folder)
    {
        CheckSize();
        Directory.CreateDirectory(folder);
        var files = DiskFiles();
        if (files.Keys.Concat(Names).Concat(ManagedNames).Append(ManagedManifest).Append(ProjectFiles.Manifest).Append(PluginLock.FileName).Any(name => File.Exists(LocalPath(folder, name))))
            throw new IOException("脚本工程已有文件，未覆盖。");
        foreach (var (name, text) in files)
        {
            string path = LocalPath(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            file.Write(Utf8.GetBytes(text));
        }
    }

    public void Save(string folder, ScriptProject baseline)
    {
        CheckSize();
        if (CSharp != baseline.CSharp) throw new IOException("不能直接更改工程语言，请新建工程。");
        if (Read(folder) != baseline) throw new IOException("脚本已在外部更改，请先核对并重新载入。");
        var original = baseline.DiskFiles();
        var next = DiskFiles();
        var pending = new List<(string Path, string? Temp, string? Backup)>();
        int applied = 0;
        var suffix = "." + Guid.NewGuid().ToString("N");
        try
        {
            foreach (string name in next.Keys.Union(original.Keys).OrderBy(name => name == ProjectFiles.Manifest))
            {
                if (next.GetValueOrDefault(name) == original.GetValueOrDefault(name)) continue;
                string file = LocalPath(folder, name);
                if (!original.ContainsKey(name) && File.Exists(file)) throw new IOException($"已有同名文件 {name}，未覆盖。");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                string? temp = next.ContainsKey(name) ? file + suffix + ".tmp" : null;
                pending.Add((file, temp, original.ContainsKey(name) ? file + suffix + ".bak" : null));
                if (temp != null) File.WriteAllText(temp, next[name], Utf8);
            }
            foreach (var (file, temp, backup) in pending)
            {
                if (backup == null) File.Move(temp!, file);
                else if (temp == null) File.Move(file, backup);
                else File.Replace(temp, file, backup);
                applied++;
            }
        }
        catch
        {
            for (int i = applied - 1; i >= 0; i--)
            {
                var (file, _, backup) = pending[i];
                if (backup != null) File.Move(backup, file, true);
                else File.Delete(file);
            }
            throw;
        }
        finally
        {
            foreach (var (_, temp, _) in pending) if (temp != null) File.Delete(temp);
        }
        foreach (var (_, _, backup) in pending) if (backup != null) File.Delete(backup);
    }
}
