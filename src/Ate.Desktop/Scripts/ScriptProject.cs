using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ate.Scripts;

public sealed record ScriptProject(string Driver, string Items, string Flow)
{
    public static readonly IReadOnlyList<string> Names = Array.AsReadOnly(["driver.js", "items.js", "flow.js"]);
    public string Source(int index) => index switch
    {
        0 => Driver, 1 => Items, 2 => Flow, _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
    public ScriptProject WithSource(int index, string text) => index switch
    {
        0 => this with { Driver = text }, 1 => this with { Items = text }, 2 => this with { Flow = text },
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    public string Digest() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));

    public static ScriptProject Example()
    {
        string Read(string name)
        {
            using var stream = typeof(ScriptProject).Assembly.GetManifestResourceStream("Ate.Example." + name)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        return new(Read(Names[0]), Read(Names[1]), Read(Names[2]));
    }

    private static readonly UTF8Encoding Utf8 = new(false, true);
    public void CheckSize()
    {
        foreach (int i in Enumerable.Range(0, 3))
            if (Utf8.GetByteCount(Source(i)) > 65536)
                throw new InvalidDataException($"{Names[i]} 超过 64 KiB。");
    }

    public static ScriptProject Read(string folder)
    {
        string Load(string name)
        {
            string file = Path.Combine(folder, name);
            if (new FileInfo(file).Length > 65539) throw new InvalidDataException($"{name} 超过 64 KiB。");
            return File.ReadAllText(file, Utf8);
        }
        var project = new ScriptProject(Load(Names[0]), Load(Names[1]), Load(Names[2]));
        project.CheckSize();
        return project;
    }

    public void Create(string folder)
    {
        CheckSize();
        Directory.CreateDirectory(folder);
        if (Names.Any(name => File.Exists(Path.Combine(folder, name))))
            throw new IOException("脚本工程已有文件，未覆盖。");
        for (int i = 0; i < Names.Count; i++)
        {
            using var file = new FileStream(Path.Combine(folder, Names[i]), FileMode.CreateNew, FileAccess.Write);
            file.Write(Utf8.GetBytes(Source(i)));
        }
    }

    public void Save(string folder, ScriptProject baseline)
    {
        CheckSize();
        if (Read(folder) != baseline) throw new IOException("脚本已在外部更改，请先核对并重新载入。");
        for (int i = 0; i < Names.Count; i++)
        {
            if (Source(i) == baseline.Source(i)) continue;
            string file = Path.Combine(folder, Names[i]);
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, Source(i), Utf8);
                File.Move(temp, file, true);
            }
            finally { File.Delete(temp); }
        }
    }
}
