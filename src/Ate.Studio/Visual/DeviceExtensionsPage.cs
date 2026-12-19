using Ate.Devices;
using Ate.Extensions;
using Ate.Simulation;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string?>? ChooseDeviceExtension;
    private string? _catalogSelection;

    private void DeviceExtensionsPage(Panel tools, ScrollViewer board, Panel props)
    {
        var store = DeviceExtensionStore.Local;
        var body = new Panel { Padding = new(18, 12), Spacing = 8 };
        board.Content = body;
        void SelectEntry(string? key)
        {
            _catalogSelection = key;
            Refresh();
        }
        void Update(Func<DeviceCatalog, DeviceCatalog> change, string? select, string message)
        {
            store.Update(change);
            SelectEntry(select);
            Status = message + "。已接纳的运行继续使用原版本。";
        }
        tools.Add(Section("本机扩展"), Key("安装驱动包…", () => Guard(() =>
        {
            if (ChooseDeviceExtension?.Invoke() is not { } path) return;
            var package = DriverPackage.Read(path);
            Update(c => c.Install(package), package.Driver.Digest, "已核对驱动包。新安装的版本需要另行授权");
        })), Row("刷新目录", () => Guard(Refresh)));
        DeviceCatalog catalog;
        try { catalog = store.Read(); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            body.Add(Section("无法核对设备扩展目录"), Hint(e.Message), Hint("请从可信备份恢复目录，然后重新检查。"));
            return;
        }
        static string Grant(DeviceAudience grant) => grant switch
        {
            DeviceAudience.Both => "Studio 和 Runner", DeviceAudience.Runner => "仅 Runner",
            DeviceAudience.Studio => "仅 Studio", _ => "未授权"
        };
        static string Version(SimpleSharp.TestEngine.TestExtensionId id) => id.Id + "  v" + id.Version;
        var selected = catalog.Installed.FirstOrDefault(e => e.Driver.Digest == _catalogSelection);
        var module = DeviceModules.All.FirstOrDefault(m => m.Identity.Id == _catalogSelection) ?? DeviceModules.All[0];
        tools.Add(Section($"驱动版本 · {catalog.Installed.Length}"));
        if (catalog.Installed.Length == 0) tools.Add(Hint("安装 .ateext 后，核对源码和权限再启用。"));
        foreach (var entry in catalog.Installed.OrderBy(i => i.Driver.Id).ThenByDescending(i => i.Driver.Version))
        {
            var driver = entry.Driver;
            var button = Row(driver.Id + "   " + driver.Version, () => Guard(() => SelectEntry(driver.Digest)), entry == selected);
            button.ToolTipText = driver.Id + "@" + driver.Version + "  " + Grant(entry.Grant);
            tools.Add(button);
        }
        tools.Add(Section("内置能力"));
        foreach (var item in DeviceModules.All)
        {
            var inactive = DeviceModules.Resolve([item.Identity], DeviceModules.All).Any(catalog.Disabled.Contains);
            var button = Row(item.Title + (inactive ? " · 停用" : ""), () => Guard(() => SelectEntry(item.Identity.Id)),
                selected == null && module == item);
            button.ToolTipText = Version(item.Identity);
            tools.Add(button);
        }
        void Heading(string text, string label)
        {
            body.Add(new TextBlock { Text = text, FontSize = 23, Wrap = true, Margin = new(0, 4) },
                new TextBlock { Text = label, Wrap = true, Foreground = Color.FromRgb(0x075FAB) });
        }
        props.Add(Section("工程依赖"), Key("检查当前工程", () => Guard(() =>
        {
            var drivers = Project.DeviceRoles?.Select(r => r.Driver).Distinct().ToArray() ?? [];
            var fresh = store.Read();
            var problems = new List<string>();
            foreach (var driver in drivers)
            foreach (var audience in new[] { DeviceAudience.Studio, DeviceAudience.Runner })
            {
                try { fresh.Authorize(driver, audience); }
                catch (InvalidDataException e) { problems.Add(audience + " · " + e.Message); }
            }
            var message = drivers.Length == 0 ? "当前工程尚未引用设备驱动。" :
                problems.Count == 0 ? $"本机 Studio 与 Runner 均可执行 {drivers.Length} 个驱动。" : string.Join("\n", problems.Distinct());
            Status = message.Split('\n')[0];
            props.Add(Hint(message));
        })));
        if (selected == null)
        {
            bool enabled = !catalog.Disabled.Contains(module.Identity);
            var dependencies = DeviceModules.Resolve(module.Requires, DeviceModules.All);
            bool ready = enabled && !dependencies.Any(catalog.Disabled.Contains);
            Heading(module.Title, Version(module.Identity) + (ready ? "    已启用" : enabled ? "    依赖已停用" : "    已停用"));
            body.Add(Section("已登记能力"));
            foreach (var capability in module.Capabilities) body.Add(Hint(capability));
            if (dependencies.Length != 0)
            {
                body.Add(Section("所需扩展"));
                foreach (var dependency in dependencies)
                    body.Add(Row(Version(dependency) + (catalog.Disabled.Contains(dependency) ? "  ·  已停用" : ""),
                        () => Guard(() => SelectEntry(dependency.Id))));
            }
            foreach (var d in SimulationRuntime.Domains.Where(d => d.Extension.Identity == module.Identity))
            {
                body.Add(Section("标准设备接口"), Hint($"{d.Contract.Identity.Id}   v{d.Contract.Identity.Version}"));
                foreach (var method in d.Contract.Methods)
                    body.Add(Hint(method.Name + " (" + string.Join(", ", method.Inputs.Select(i => i.Name + " " + i.Unit)) + ")"
                        + (method.Outputs.Count == 0 ? "" : "  →  " + string.Join(", ", method.Outputs.Select(o => o.Name)))));
            }
            props.Add(Section("本机状态"));
            if (module.Fixed) props.Add(Hint("宿主组件随应用发布。"));
            else props.Add(Key(enabled ? "停用此扩展" : "启用此扩展", () => Guard(() =>
                Update(c => c.Toggle(module.Identity.Id, !enabled), module.Identity.Id, enabled ? "已停用" : "已启用"))));
            props.Add(Hint("停用会影响依赖该能力的工程。打开和检查历史记录仍然可用。"));
            return;
        }

        var current = selected.Driver;
        var selection = catalog.Selection(current.Id);
        bool active = catalog.Active(current);
        Heading(current.Id + "   " + current.Version, (active ? "当前版本" : "已安装") + "   ·   " + Grant(selected.Grant));
        var domain = DeviceHost.Current.Describe(current.Interface);
        body.Add(Hint($"{domain.Title}  /  {current.Interface.Id} v{current.Interface.Version}  /  {current.Language}"),
            Section("驱动内容摘要"), Hint(current.Digest), Section("依赖与授权"));
        foreach (var id in selected.Package.Requires)
            body.Add(Row(Version(id) + (catalog.Disabled.Contains(id) ? "   ·   已停用" : ""), () => Guard(() => SelectEntry(id.Id))));
        body.Add(Section("驱动源码 · 只读"), new ScrollViewer
        {
            Height = 320, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new ScriptEditor { Text = current.Source, IsReadOnly = true, AccessibleName = "待核准的驱动源码" }
        });
        var scopes = new[] { DeviceAudience.Studio, DeviceAudience.Runner, DeviceAudience.Both };
        var grant = Options(props, "本机权限", scopes.Select(Grant).ToArray(), Grant(selected.Grant));
        grant.AccessibleName = "本机权限";
        props.Add(Hint("仅在核对驱动来源和内容后授权。新版启用后，引用旧版的工程需要切换或回滚。"),
            Key("授权并启用此版本", () => Guard(() => Update(c => c.Enable(current.Digest, scopes[grant.SelectedIndex]),
                current.Digest, "已更新本机驱动授权"))));
        if (active && selection?.Previous is { } previous)
        {
            var prior = catalog.Find(previous);
            props.Add(Key("回滚到 " + prior.Driver.Version, () => Guard(() =>
                Update(c => c.Rollback(current.Digest), previous, "已切换到上一版本"))), Hint("上一版本权限 · " + Grant(prior.Grant)));
        }
        if (selected.Grant != DeviceAudience.None)
            props.Add(Key("撤销此版本授权", () => Guard(() => Update(c => c.Disable(current.Digest), current.Digest, "已撤销授权"))));
        else props.Add(Key("卸载此版本", () => Guard(() => Update(c => c.Remove(current.Digest), null, "已卸载版本"))));
    }
}
