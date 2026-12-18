using System.Diagnostics;
using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private readonly string _session = $"{Environment.ProcessId}-{Guid.NewGuid():N}.atevis";
    private string RecoveryFolder => Path.Combine(Folder, "recovery");

    private void Checkpoint()
    {
        var file = Path.Combine(RecoveryFolder, _session);
        try
        {
            if (_saved != ProjectDigest) Project.Save(file);
            else if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Write("错误", "无法更新恢复副本    " + error.Message);
        }
    }

    private void DiscardCheckpoint()
    {
        var file = Path.Combine(RecoveryFolder, _session);
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Write("错误", "无法删除恢复副本    " + error.Message);
        }
    }

    private static bool OwnerExited(string file)
    {
        var name = Path.GetFileName(file);
        if (!int.TryParse(name.Split('-')[0], out int pid) || pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException) { return true; }
    }

    private void RecoveryMenu()
    {
        var menu = Shell.Find<MenuItem>("RecoverMenu");
        foreach (var old in menu.Children.OfType<MenuItem>().ToArray()) menu.Remove(old);
        menu.IsEnabled = false;
        if (!Directory.Exists(RecoveryFolder)) return;
        try
        {
            foreach (var path in Directory.EnumerateFiles(RecoveryFolder, "*.atevis").Where(OwnerExited)
                         .OrderByDescending(File.GetLastWriteTimeUtc))
            {
                try
                {
                    var snapshot = VisualProject.Read(path);
                    var item = new MenuItem { Text = $"{snapshot.Name}    {File.GetLastWriteTime(path):yyyy-MM-dd HH:mm:ss}" };
                    item.Click += (_, _) => Guard(() => Recover(path));
                    menu.Add(item);
                    menu.IsEnabled = true;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException)
                {
                    Log.Write("错误", "无法读取恢复副本    " + error.Message);
                }
            }
            if (menu.IsEnabled) Log.Write("恢复", "存在未保存的修改，请在文件菜单选择“恢复异常退出的工程”");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Write("错误", "无法列出恢复副本    " + error.Message);
        }
    }

    internal void Recover(string path)
    {
        var snapshot = VisualProject.Read(path);
        if (ChooseSavePath?.Invoke(snapshot.Name[..Math.Min(45, snapshot.Name.Length)] + "-恢复.atevis") is not { } file) return;
        if (!file.EndsWith(".atevis", StringComparison.OrdinalIgnoreCase)) file += ".atevis";
        if (Dirty) Save();
        var copy = snapshot with { Name = Path.GetFileNameWithoutExtension(file) };
        copy.Save(file, overwrite: false);
        Replace(copy, Path.GetFullPath(file));
        RecentProjects(_path);
        File.Delete(path);
        RecoveryMenu();
        Status = "已恢复到新工程    " + copy.Name;
    }
}
