using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private PluginLock? _pluginSource;
    private PluginPackage? _candidate;
    private int _pluginRow = -1;
    private readonly HashSet<string> _grants = [];
    [Observable] private string _pluginList = "尚未安装插件";
    [Observable] private string _pluginDescription = "选择可信来源的 .ateplugin 文件。";
    [Observable] private string _pluginCode = "";
    [Observable] private string _grantDriver = "驱动";
    [Observable] private string _grantItems = "测试项";
    [Observable] private string _grantFlow = "流程";
    [Observable] private bool _offersDriver;
    [Observable] private bool _offersItems;
    [Observable] private bool _offersFlow;
    [Observable] private bool _hasPlugins;
    [Observable] private bool _canRemovePlugin;
    [Observable] private bool _canInstallPlugin;
    internal Func<string?>? ChoosePluginPath { get; set; }
    internal bool PluginsDirty => !Equals(_scripts?.Plugins, _savedScripts?.Plugins);
    internal PluginLock? CurrentPlugins => _scripts?.Plugins;

    [Command] private void ShowPlugins()
    {
        if (ManagedProject) { ScriptStatus = "C# 工程仅使用当前工程内的驱动与公共库。"; return; }
        DockRequested?.Invoke("@plugins");
    }

    private void RefreshPlugins(bool force = false)
    {
        if (!force && ReferenceEquals(_pluginSource, CurrentPlugins)) return;
        _pluginSource = CurrentPlugins;
        HasPlugins = _pluginSource != null;
        SelectPlugin(0);
    }

    private void SelectPlugin(int index)
    {
        var entries = CurrentPlugins?.Entries ?? [];
        _pluginRow = entries.Length == 0 ? -1 : (index + entries.Length) % entries.Length;
        var row = _pluginRow < 0 ? null : entries[_pluginRow];
        PreviewPlugin(row?.Package, row?.Grant, false);
    }

    private void PreviewPlugin(PluginPackage? package, string? grant, bool migrated)
    {
        _candidate = package;
        _grants.Clear();
        if (grant != null) _grants.UnionWith(grant.Split(','));
        else _pluginRow = -1;
        CanRemovePlugin = _pluginRow >= 0;
        PluginList = CurrentPlugins == null ? "尚未安装插件" : string.Join("\n\n", CurrentPlugins.Entries.Select((e, i) =>
            (i == _pluginRow ? "▶  " : "    ") + e.Plugin.Id + "  " + e.Plugin.Version + "\n    " + e.Grant));
        PluginCode = "";
        PluginDescription = "选择可信来源的 .ateplugin 文件。";
        if (package != null)
        {
            var p = package.Plugin;
            string origin = migrated ? "已迁移 v1 → v2" : grant == null ? "待安装" : "工程内";
            PluginDescription = $"{origin}    {p.Id}  {p.Version}    require('plugin:{p.Id}')";
            PluginCode = $"SHA-256\n{package.Checksum[..32]}\n{package.Checksum[32..]}\n入口    {p.Entry}    申请    {p.Roles}\n依赖    " +
                (p.Requires == "" ? "无" : p.Requires) + "\n\n" +
                string.Join("\n\n", p.Files.Files.Select(f => $"── {f.Path} ──\n{f.Text}"));
        }
        UpdateGrants();
    }

    private void UpdateGrants()
    {
        var declared = _candidate?.Plugin.Roles.Split(',') ?? [];
        OffersDriver = declared.Contains("driver");
        OffersItems = declared.Contains("items");
        OffersFlow = declared.Contains("flow");
        CanInstallPlugin = _candidate != null && _grants.Count != 0;
        string Icon(string role) => _grants.Contains(role) ? "✓  " : "□  ";
        GrantDriver = Icon("driver") + "驱动";
        GrantItems = Icon("items") + "测试项";
        GrantFlow = Icon("flow") + "流程";
    }

    private void ToggleGrant(string role)
    {
        if (_candidate == null || !_candidate.Plugin.Roles.Split(',').Contains(role)) return;
        if (!_grants.Add(role)) _grants.Remove(role);
        UpdateGrants();
    }

    [Command] private void PermitDriver() => ToggleGrant("driver");
    [Command] private void PermitItems() => ToggleGrant("items");
    [Command] private void PermitFlow() => ToggleGrant("flow");
    [Command] private void NextPlugin() => SelectPlugin(_pluginRow + 1);
    [Command] private void PreviousPlugin() => SelectPlugin(_pluginRow < 0 ? -1 : _pluginRow - 1);
    [Command] private void InspectPlugin() => StudioAction(() =>
    {
        var path = ChoosePluginPath?.Invoke();
        if (path == null) return;
        PreviewPlugin(null, null, false);
        var (package, migrated) = PluginCatalog.Inspect(path);
        PreviewPlugin(package, null, migrated);
        ScriptStatus = "尚未安装。请先核对来源、完整摘要及源码，再选择入口权限。";
    });

    [Command] private void InstallPlugin() => ChangePlugin(false);
    [Command] private void RemovePlugin() => ChangePlugin(true);
    private void ChangePlugin(bool remove) => StudioAction(() =>
    {
        if (ManagedProject) throw new InvalidOperationException("C# 工程不支持 JavaScript 插件。");
        if (_candidate == null || (remove ? !CanRemovePlugin : !CanInstallPlugin)) return;
        if (ManualConnected) throw new IOException("请先断开手动仪器连接。");
        var chosen = _candidate;
        string grant = string.Join(',', chosen.Plugin.Roles.Split(',').Where(_grants.Contains));
        var changed = PluginCatalog.Change(_scripts!, chosen, remove ? null : grant);
        if (_scripts == changed) { ScriptStatus = "该插件及授权已生效。"; return; }
        PushUndo();
        _scripts = changed;
        UpdateScriptTitle();
        if (!remove) SelectPlugin(Array.FindIndex(CurrentPlugins!.Entries, e => e.Package == chosen));
        ScriptStatus = $"{(remove ? "已移除" : "已应用")} {chosen.Plugin.Id} {chosen.Plugin.Version} 至草稿，请保存工程。";
    });
}
