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
        if (Project.HasInspectionPlan) ShowPcs("准备清单");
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
        SaveSnapshot(snapshot, SavePath(snapshot));
    }

    private string SavePath(VisualProject snapshot) => _path != null && snapshot.Name == Project.Name
        ? Path.GetFullPath(_path) : AvailablePath(snapshot.Name);

    private string AvailablePath(string name)
    {
        var path = Path.Combine(Folder, name + ".atevis");
        for (int suffix = 2; File.Exists(path); suffix++)
            path = Path.Combine(Folder, $"{name}-{suffix}.atevis");
        return Path.GetFullPath(path);
    }

    private void SaveSnapshot(VisualProject snapshot, string path)
    {
        var digest = WriteSnapshot(snapshot, path, _path == path, _saved, default);
        Saved(snapshot, path, digest);
    }

    private static string WriteSnapshot(VisualProject snapshot, string path, bool overwrite, string? saved, CancellationToken token)
    {
        snapshot.Validate();
        if (File.Exists(path) && (!overwrite || VisualProject.Read(path, token).Digest() != saved))
            throw new IOException("文件已存在或被外部修改，请另存为新文件。");
        token.ThrowIfCancellationRequested();
        snapshot.Save(path, overwrite);
        return snapshot.Digest();
    }

    private void Saved(VisualProject snapshot, string path, string digest)
    {
        Project = snapshot;
        _checkedSnapshot = snapshot;
        _saved = _checkedDigest = digest;
        Name.Text = snapshot.Name;
        _path = path;
        Checkpoint();
        RecentProjects(path);
        UpdateHeader();
        Status = "已保存    " + path;
    }

    private void CheckPlan(bool publish)
    {
        var snapshot = Project with { Name = Name.Text.Trim() };
        var path = publish ? SavePath(snapshot) : null;
        var activeProfile=Stations;
        var overwrite = path == _path;
        var saved = _saved;
        var directory = Path.Combine(Folder, "packages");
        var token = (_stop = new()).Token;
        Status = publish ? "正在检查发布内容，可点击停止" : "正在检查执行计划，可点击停止";
        Transport();
        Pending = Task.Run(() =>
        {
            string? digest = null, package = null, error = null;
            try
            {
                int records = (snapshot.Tables ?? []).Sum(t => t.Records.Length) +
                    (snapshot.Pcs?.Cases ?? []).Count(c => c.Capture != null);
                VisualRun.Check(snapshot, token, PcsProgress(token, "正在检查记录", records));
                if(snapshot.Program!=null || snapshot.Composition!=null && activeProfile!=null)
                    _=StationPlan.For(snapshot,activeProfile);
                if (path != null)
                {
                    _dispatcher.TryPost(() =>
                    {
                        if (!token.IsCancellationRequested) Status = "正在保存工程并核验运行包，可点击停止";
                    });
                    digest = WriteSnapshot(snapshot, path, overwrite, saved, token);
                    package = RunPackage.PublishChecked(directory, snapshot, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { error = ex.Message; }
            _dispatcher.TryPost(() =>
            {
                _stop?.Dispose();
                _stop = null;
                Transport();
                // Saving the source can succeed even if the subsequent package write is cancelled.
                if (digest != null) Saved(snapshot, path!, digest);
                if (error != null)
                {
                    Status = error;
                    Log.Write("错误", error);
                }
                else if (package != null)
                {
                    LastPackage = package;
                    Log.Write("发布", package);
                    Status = "已发布    " + Path.GetFileName(package);
                }
                else if (token.IsCancellationRequested)
                    Status = digest != null ? "工程已保存，已取消发布" : publish ? "已取消发布" : "已取消检查";
                else Status = "执行计划检查通过";
            });
        });
    }
}
