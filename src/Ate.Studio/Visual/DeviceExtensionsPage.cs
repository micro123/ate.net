using Ate.Devices;
using Ate.Controls;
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
        var body = new Panel { Padding = new(16, 14), Spacing = 10 };
        board.Content = body;
        Button Command(string title,Action action,bool primary=false) => StudioUi.Command(title,()=>Guard(action),primary);
        void Group(Panel host,string icon,string title) => StudioUi.Section(host,icon,title);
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
        Group(tools,"library","本机扩展");
        tools.Add(Command("设计组合设备",()=>OpenComposites("并用组合")));
        tools.Add(Command("安装驱动包…", () =>
        {
            if (ChooseDeviceExtension?.Invoke() is not { } path) return;
            var package = DriverPackage.Read(path);
            Update(c => c.Install(package), package.Driver.Digest, "已核对驱动包。新安装的版本需要另行授权");
        },true), Command("刷新目录",Refresh));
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
        Group(tools,"scripts",$"驱动版本    {catalog.Installed.Length}");
        if (catalog.Installed.Length == 0) tools.Add(StudioUi.Text("尚未安装驱动包。安装后可核对源码和权限。",13,StudioUi.Muted));
        Button Entry(string label,string icon,string id,bool active)
        {
            var row=StudioUi.Columns("18,*",DesktopIcons.Create(icon,16),StudioUi.Text(label,14,
                active?StudioUi.Accent:StudioUi.Body));
            row.RowSpec="auto";
            row.Padding=new(8,7);
            var entry=StudioUi.Link(label,()=>Guard(()=>SelectEntry(id)),row);
            if (active) entry.NormalColor=StudioUi.Tint;
            return entry;
        }
        foreach (var entry in catalog.Installed.OrderBy(i => i.Driver.Id).ThenByDescending(i => i.Driver.Version))
        {
            var driver = entry.Driver;
            var button = Entry(driver.Id+"   "+driver.Version,"scripts",driver.Digest,entry==selected);
            button.ToolTipText = driver.Id + "@" + driver.Version + "  " + Grant(entry.Grant);
            tools.Add(button);
        }
        Group(tools,"blocks","内置能力");
        foreach (var item in DeviceModules.All)
        {
            var inactive = DeviceModules.Resolve([item.Identity], DeviceModules.All).Any(catalog.Disabled.Contains);
            var button = Entry(item.Title+(inactive?" · 停用":""),inactive?"pause":item.Fixed?"bench":"blocks",
                item.Identity.Id,selected==null && module==item);
            button.ToolTipText = Version(item.Identity);
            tools.Add(button);
        }
        void Heading(string text,string label,string state,bool ready)
        {
            var caption=StudioUi.Stack(5,StudioUi.Text(text,20,StudioUi.Ink),StudioUi.Text(label,13,StudioUi.Muted));
            var status=ready?StudioUi.Tag(state,StudioUi.Good,StudioUi.Mint):StudioUi.Tag(state,StudioUi.Danger,StudioUi.Rose);
            var head=StudioUi.Columns("28,*,auto",DesktopIcons.Create("library",24),caption,status);
            head.RowSpec="auto";
            body.Add(StudioUi.Surface(head,14,StudioUi.Soft));
        }
        void Dependency(SimpleSharp.TestEngine.TestExtensionId id)
        {
            bool disabled=catalog.Disabled.Contains(id);
            var label=Version(id);
            var row=StudioUi.Columns("30,*,auto",new StudioUi.Wire(),StudioUi.Text(label,14,StudioUi.Ink),
                disabled?StudioUi.Tag("已停用",StudioUi.Danger,StudioUi.Rose):StudioUi.Tag("查看依赖"));
            row.RowSpec="auto";
            row.Padding=new(5,7);
            body.Add(StudioUi.Link(label,()=>Guard(()=>SelectEntry(id.Id)),row));
        }
        Group(props,"inspection","工程依赖");
        var results=StudioUi.Text("",13,StudioUi.Body);
        results.Visible=false;
        props.Add(Command("检查当前工程",() =>
        {
            var drivers = Project.DeviceRoles?.Select(r => r.Driver).Distinct().ToArray() ?? [];
            var fresh = store.Read();
            var problems = new List<string>();
            foreach (var driver in drivers) problems.AddRange(DeviceAuthor.Errors(fresh, driver, Project.Program?.Environment.Segmented == true));
            var message = drivers.Length == 0 ? "当前工程尚未引用设备驱动。" :
                problems.Count == 0 ? $"本机 Studio 与 Runner 均可执行 {drivers.Length} 个驱动。" : string.Join("\n", problems.Distinct());
            Status = message.Split('\n')[0];
            results.Text=message;
            results.Visible=true;
            results.Foreground=problems.Count==0 ? StudioUi.Good : StudioUi.Danger;
        }),results);
        if (selected == null)
        {
            bool enabled = !catalog.Disabled.Contains(module.Identity);
            var dependencies = DeviceModules.Resolve(module.Requires, DeviceModules.All);
            bool ready = enabled && !dependencies.Any(catalog.Disabled.Contains);
            Heading(module.Title,Version(module.Identity),ready?"已启用":enabled?"依赖已停用":"已停用",ready);
            Group(body,"blocks","已登记能力");
            foreach (var capability in module.Capabilities)
            {
                var line=StudioUi.Columns("20,*",DesktopIcons.Create("check",16),StudioUi.Text(capability,15));
                line.RowSpec="auto";
                line.Padding=new(8,6);
                body.Add(line);
            }
            if (dependencies.Length != 0)
            {
                Group(body,"branch","所需扩展");
                foreach (var dependency in dependencies) Dependency(dependency);
            }
            foreach (var d in SimulationRuntime.Domains.Where(d => d.Extension.Identity == module.Identity))
            {
                Group(body,"instrument","标准设备接口");
                body.Add(StudioUi.Text($"{d.Contract.Identity.Id}  v{d.Contract.Identity.Version}",14,StudioUi.Accent));
                foreach (var method in d.Contract.Methods)
                    body.Add(StudioUi.Surface(StudioUi.Text(DriverDraft.Signature(method),14),9,StudioUi.Soft,false));
            }
            Group(props,"station","本机状态");
            if (module.Fixed) props.Add(StudioUi.Tag("应用内置"),StudioUi.Text("宿主组件随应用发布。",13,StudioUi.Muted));
            else props.Add(Command(enabled?"停用此扩展":"启用此扩展",() =>
                Update(c=>c.Toggle(module.Identity.Id,!enabled),module.Identity.Id,enabled?"已停用":"已启用")),
                StudioUi.Text("停用会影响依赖该能力的工程。仍可查看历史记录。",13,StudioUi.Muted));
            return;
        }

        var current = selected.Driver;
        var selection = catalog.Selection(current.Id);
        bool active = catalog.Active(current);
        Heading(current.Id+"   "+current.Version,Grant(selected.Grant),active?"当前版本":"已安装",active);
        var domain = current.Domain;
        if (catalog.Available(DeviceAudience.Studio).Contains(current))
            props.Add(Key("在工程中添加角色", () => Guard(() => ManageRoles(driver:current))));
        body.Add(StudioUi.Text($"{domain.Title}     {current.Interface.Id} v{current.Interface.Version}     {current.Language}",15));
        if (current.Definition is { } text)
        {
            var spec = LineDefinition.Parse(text);
            Group(body,"instrument","非标准设备 · 虚拟 UART");
            foreach (var field in spec.Registers)
                body.Add(Hint(FormattableString.Invariant(
                    $"{field.Name}    {field.Minimum} 至 {field.Maximum} {field.Unit}    初值 {field.Initial}    小数位 {field.Decimals}    回读整数位 {field.ReadDigits}")));
            foreach (var method in spec.Actions)
                body.Add(Hint($"{method.Title}    {method.Name}    {method.Kind}    {method.Command}    {method.Register}" +
                    (method.OnlyOn == null ? "" : "    专属 · " + string.Join("、",method.OnlyOn))));
            if (domain.Family is { } family)
            {
                Group(body,"instrument","系列型号与有效方法");
                foreach (var model in family.Models)
                    body.Add(Hint($"{model.Title} · {model.Id}\n" + string.Join("    ",model.Operations.Select(m =>
                        m.Method + (m.Minimum == null ? "" : m.Options.IsDefault ? $" ({m.Minimum} … {m.Maximum})" :
                            " (" + string.Join("、",m.Options.Select(o => o.Title)) + ")")))));
            }
            if (spec.Waveform is { } wave)
                body.Add(Hint($"任意波仿真    槽 1 至 {spec.MaxSlot}    正弦码 {wave.SineCode}    首槽码 {wave.FirstCode}"));
            if (spec.Sine is { } sine)
                body.Add(Hint($"正弦仿真    频率 {sine.Frequency}    峰峰值 {sine.PeakToPeak}"));
            if (spec.Find("on") != null)
                body.Add(Hint($"关闭码 {spec.OffCode}    开启码 {spec.OnCode}    退出时自动关闭并回读，使用整机独占。"));
        }
        Group(body,"inspection","驱动内容摘要");
        body.Add(StudioUi.Text(current.Digest,13,StudioUi.Muted));
        Group(body,"branch","依赖与授权");
        foreach (var id in selected.Package.Requires) Dependency(id);
        Group(body,"scripts","驱动源码 · 只读");
        body.Add(new ScrollViewer
        {
            Height = 320, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new ScriptEditor { Text = current.Source, IsReadOnly = true, AccessibleName = "待核准的驱动源码" }
        });
        var scopes = new[] { DeviceAudience.Studio, DeviceAudience.Runner, DeviceAudience.Both };
        var grant = Options(props, "本机权限", scopes.Select(Grant).ToArray(), Grant(selected.Grant));
        grant.AccessibleName = "本机权限";
        props.Add(Hint("仅在核对驱动来源和内容后授权。新版启用后，引用旧版的工程需要切换或回滚。"),
            Command("授权并启用此版本", () => Update(c => c.Enable(current.Digest, scopes[grant.SelectedIndex]),
                current.Digest, "已更新本机驱动授权"),true));
        if (current.RequestLeases)
        {
            var link = current.Domain.DefaultLink;
            props.Add(Section("分时申请 · "+Grant(selected.LeaseGrant)),
                Hint(Ate.Components.ProgramCapabilities.DescribeLeases(new("preview",current,link),link)));
            if (active && selected.Grant != DeviceAudience.None)
                props.Add(Hint("选择上方本机权限后单独核准分时，不能超出已授权的运行范围。"),
                    Command("核准所选范围分时",()=>Update(c=>c.GrantLeases(current.Digest,scopes[grant.SelectedIndex]),
                        current.Digest,"已核准该版本的分时申请")));
            if (selected.LeaseGrant != DeviceAudience.None)
                props.Add(Command("撤销分时权限",()=>Update(c=>c.GrantLeases(current.Digest,DeviceAudience.None),
                    current.Digest,"已撤销分时权限，保留运行授权")));
        }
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
