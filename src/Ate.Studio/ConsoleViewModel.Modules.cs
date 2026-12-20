using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    [Observable] private string _newFilePath = "lib/sample.js";
    public ModuleMap? Dependencies { get; private set; }
    public string DependencyInfo => Dependencies?.Describe() ?? "";
    private string[] _fileNames = ScriptProject.Names.ToArray();
    public ProjectEntry[] Entries { get; private set; } = ProjectTreeEntries(ScriptProject.Names);
    internal IReadOnlyList<string> FileNames => _fileNames;
    internal int FileIndex(string name) => Array.IndexOf(_fileNames, name);
    internal int FileCount => _scripts?.FileCount ?? 4;
    private string FileName(int index) => _scripts?.FileName(index) ?? ScriptProject.Names[index];
    internal static bool IsScript(string name) => name.EndsWith(".js", StringComparison.Ordinal) || name.EndsWith(".cs", StringComparison.Ordinal);

    private static ProjectEntry[] ProjectTreeEntries(IReadOnlyList<string> files)
    {
        int folderKey = 102;
        var roots = new List<ProjectEntry>
        {
            new(100, "测试程序", [new(1, files[0], []), new(2, files[1], []), new(3, files[2], [])]),
            new(101, "虚拟实验室", [new(4, files[3], [])])
        };
        ProjectEntry[] Children(IEnumerable<(int Id, string Name)> source) =>
            source.GroupBy(x => x.Name.Split('/')[0]).Select(group =>
            {
                var item = group.First();
                return item.Name.Contains('/')
                    ? new ProjectEntry(++folderKey, group.Key, Children(group.Select(x => (x.Id, x.Name[(group.Key.Length + 1)..]))))
                    : new ProjectEntry(item.Id, item.Name, []);
            }).ToArray();
        if (files.Count > 4)
            roots.Add(new(102, "模块与资源", Children(files.Select((file, index) => (index + 1, file)).Skip(4))));
        return roots.ToArray();
    }

    private void RefreshFileNames()
    {
        var files = Enumerable.Range(0, FileCount).Select(FileName).ToArray();
        if (_fileNames.SequenceEqual(files)) return;
        _fileNames = files;
        Entries = ProjectTreeEntries(files);
        OnPropertyChanged(nameof(Entries));
    }

    [Command] private void ShowModules() => DockRequested?.Invoke("modules");

    internal Func<string?>? ChooseImportPath { get; set; }

    [Command] private void ImportModule() => StudioAction(() =>
    {
        var path = ChooseImportPath?.Invoke();
        if (path == null) return;
        string name = NewFilePath.Trim();
        if (name.Length == 0 || name.EndsWith('/')) name += Path.GetFileName(path);
        if (!Path.GetExtension(name).Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请填写相同扩展名的目标文件名，或以 / 结尾的目录。");
        if (new FileInfo(path).Length > 65539) throw new InvalidDataException("单个文件不能超过 64 KiB。");
        AddModule(name, File.ReadAllText(path, new System.Text.UTF8Encoding(false, true)));
    });

    [Command] private void CreateModule() => StudioAction(() => AddModule(NewFilePath.Trim(), null));

    private void AddModule(string name, string? content)
    {
        ProjectFiles.ValidateName(name, ManagedProject);
        if (File.Exists(ScriptProject.LocalPath(_scriptFolder, name)))
            throw new IOException("工程目录已有同名文件，请先检查并将路径加入清单。");
        var project = _scripts!.AddFile(name, content ?? Path.GetExtension(name) switch
        {
            ".js" => "module.exports = {};\n", ".json" => "{}\n", _ => ""
        });
        project.CheckSize();
        PushUndo();
        _scripts = project;
        EditScript(project.FileCount - 1);
        ScriptStatus = "已加入草稿    " + name + "    保存全部后创建目录和文件。";
    }

    private void SetDependencies(ModuleMap? map)
    {
        if (Dependencies == map) return;
        Dependencies = map;
        OnPropertyChanged(nameof(Dependencies));
        OnPropertyChanged(nameof(DependencyInfo));
    }

    [Command] private void ShowDependencies() => StudioAction(() =>
    {
        if (ManagedProject) { ShowManagedSdk(); return; }
        SetDependencies(null);
        SetDependencies(new ModuleMap(_scripts!, this));
        ScriptStatus = "已检查工程依赖。点击行号定位引用，点击文件名打开文件。";
    });

    internal void OpenModule(ModuleMap map, string path, int line = 0)
    {
        int file = FileIndex(path);
        if (Busy || !ReferenceEquals(Dependencies, map) || file < 0) return;
        EditScript(file);
        FocusRequested?.Invoke();
        if (line > 0) LocateSource?.Invoke(line);
    }
}
