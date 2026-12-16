using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private string LayoutFile => Path.Combine(Folder, "workspace.json");

    private void SaveWorkspace()
    {
        try
        {
            var workspace = Shell.Find<DockLayout>("Workspace").Workspace;
            var result = workspace.TrySaveLayout(out var layout);
            if (!result.Succeeded) { Log.Write("错误", "布局未保存    " + result.Outcome); return; }
            Directory.CreateDirectory(Folder);
            var temp = LayoutFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temp, layout); File.Move(temp, LayoutFile, true); }
            finally { File.Delete(temp); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Write("错误", "布局未保存    " + error.Message);
        }
    }

    internal async Task RestoreWorkspace()
    {
        if (!File.Exists(LayoutFile)) return;
        try
        {
            if (new FileInfo(LayoutFile).Length > 256 * 1024) throw new InvalidDataException("布局文件过大");
            var workspace = Shell.Find<DockLayout>("Workspace").Workspace;
            var restored = await workspace.RestoreLayoutAsync(File.ReadAllText(LayoutFile), DockRestoreMode.AvailableItems);
            if (!restored.Succeeded) Log.Write("错误", "无法恢复停靠布局    " + restored.Outcome);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            Log.Write("错误", "无法恢复停靠布局    " + error.Message);
        }
    }
}
