using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private readonly List<string> _recent = [];
    internal Func<string, string?>? ChooseSavePath;
    private string RecentFile => Path.Combine(Folder, "recent.txt");

    private void RecentProjects(string? path = null)
    {
        try
        {
            if (path == null)
            {
                if (File.Exists(RecentFile))
                    _recent.AddRange(File.ReadLines(RecentFile).Where(File.Exists).Distinct().Take(8));
            }
            else
            {
                _openFiles.Add(path);
                _recent.Remove(path);
                _recent.Insert(0, path);
                if (_recent.Count > 8) _recent.RemoveAt(8);
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(RecentFile, _recent);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write("错误", "最近工程列表不可用    " + e.Message);
        }
        var menu = Shell.Find<MenuItem>("RecentMenu");
        foreach (var old in menu.Children.OfType<MenuItem>().ToArray()) menu.Remove(old);
        foreach (var file in _recent)
        {
            var item = new MenuItem { Text = Path.GetFileName(file) + "    " + Path.GetFileName(Path.GetDirectoryName(file)) };
            item.Click += (_, _) => Guard(() => OpenProject(file));
            menu.Add(item);
        }
        menu.IsEnabled = _recent.Count > 0;
    }

    private void OpenProject(string path)
    {
        path = Path.GetFullPath(path);
        if (_path == path && Dirty) Save();
        Replace(VisualProject.Read(path), path);
        RecentProjects(path);
    }

    internal void OpenInitialProject(string path) => Guard(() =>
    {
        OpenProject(path);
        if (Project.Pcs != null) ShowPcs("准备清单");
    });

    private void SaveAs()
    {
        if (ChooseSavePath?.Invoke(Name.Text.Trim() + ".atevis") is not { } file) return;
        if (!file.EndsWith(".atevis", StringComparison.OrdinalIgnoreCase)) file += ".atevis";
        var path = Path.GetFullPath(file);
        SaveSnapshot(Project with { Name = Path.GetFileNameWithoutExtension(path) }, path);
    }

    private void Save()
    {
        var snapshot = Project with { Name = Name.Text.Trim() };
        var path = _path == null || snapshot.Name != Project.Name ? Path.Combine(Folder, snapshot.Name + ".atevis") : _path;
        SaveSnapshot(snapshot, Path.GetFullPath(path));
    }

    private void SaveSnapshot(VisualProject snapshot, string path)
    {
        snapshot.Validate();
        if (File.Exists(path) && (_path != path || VisualProject.Read(path).Digest() != _saved))
            throw new IOException("文件已存在或被外部修改，请另存为新文件。");
        snapshot.Save(path, overwrite: path == _path);
        Project = snapshot;
        Name.Text = snapshot.Name;
        _saved = Project.Digest();
        _path = path;
        Checkpoint();
        RecentProjects(path);
        UpdateHeader();
        Status = "已保存    " + path;
    }
}
