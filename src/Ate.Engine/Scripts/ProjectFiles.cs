using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Scripts;

public sealed record ProjectFile(string Path, string Text);

// Project-relative names and immutable text are also the wire representation.
// Order is kept stable across edits, manifests, snapshots and script worker requests.
public sealed class ProjectFiles : IEquatable<ProjectFiles>
{
    internal const string Manifest = "ate.files.json";
    private readonly ProjectFile[] _files;
    public ProjectFile[] Files => _files.ToArray();
    [JsonIgnore] public int Count => _files.Length;
    public ProjectFile this[int index] => _files[index];

    [JsonConstructor]
    public ProjectFiles(ProjectFile[] files)
    {
        if (files is not { Length: > 0 and <= 48 }) throw new InvalidDataException("工程附加文件应为 1 至 48 个。");
        _files = files.ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in _files)
        {
            if (file is not { Text: not null, Path: not null }) throw new InvalidDataException("无效的工程文件。");
            ValidateName(file.Path, allowManaged: true);
            if (!names.Add(file.Path)) throw new InvalidDataException("文件名重复 " + file.Path);
        }
        foreach (var path in names)
        {
            int index = path.IndexOf('/');
            while (index >= 0)
            {
                if (names.Contains(path[..index])) throw new InvalidDataException("文件与文件夹同名 " + path);
                index = path.IndexOf('/', index + 1);
            }
        }
    }

    internal static string ValidateName(string name, bool allowManaged = false)
    {
        static bool Segment(string part)
        {
            if (part.Length is < 1 or > 64 || part[0] == '.' || part[^1] is '.' or ' ' ||
                part.Any(c => !(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ' '))) return false;
            string stem = part.Split('.')[0].Trim().ToUpperInvariant();
            return stem is not ("NUL" or "CON" or "PRN" or "AUX") &&
                !(stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsDigit(stem[3]));
        }
        var parts = name.Split('/');
        if (parts.Length > 10 || Encoding.UTF8.GetByteCount(name) > 116 ||
            !parts.All(Segment) || (Path.GetExtension(name) is not (".js" or ".json" or ".txt" or ".csv") &&
                !(allowManaged && Path.GetExtension(name) == ".cs")) ||
            ScriptProject.Names.Concat(ScriptProject.ManagedNames).Append(Manifest).Append(ScriptProject.ManagedManifest)
                .Append("BenchSdk.g.cs").Contains(parts[0], StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"无效工程路径 {name}。请使用工程内的文件，避开内置文档和清单。");
        return name;
    }

    internal int IndexOf(string path) => Array.FindIndex(_files, f => f.Path == path);
    internal ProjectFiles Replace(int index, string text)
    {
        var files = Files;
        files[index] = files[index] with { Text = text };
        return new(files);
    }

    public bool Equals(ProjectFiles? other) => ReferenceEquals(this, other) ||
        other != null && _files.AsSpan().SequenceEqual(other._files);
    public override bool Equals(object? other) => Equals(other as ProjectFiles);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var file in _files) hash.Add(file);
        return hash.ToHashCode();
    }
}
