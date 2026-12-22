using System.Globalization;
using Ate.Controls;
using Ate.Devices;
using Ate.Extensions;
using Ate.Simulation;
using Ate.Views;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private string? _roleSelection;
    private DeviceDriver? _newRole;
    private bool _browseRoles;

    private void ManageRoles(string? select = null, DeviceDriver? driver = null, bool browse = false)
    {
        _browseRoles = browse;
        _roleSelection = select;
        _newRole = driver;
        Page = "设备角色";
        Refresh();
    }

    private void DeviceRolesPage(Panel tools, ScrollViewer board, Panel props)
    {
        var body = new Panel { Padding = new(16, 12), Spacing = 8 };
        board.Content = body;
        var roles = Project.DeviceRoles ?? [];
        var selected = !_browseRoles && _newRole == null ? roles.FirstOrDefault(r => r.Id == _roleSelection) ?? roles.FirstOrDefault() : null;
        void OpenExtensions()
        {
            Page = "设备扩展";
            Refresh();
        }
        void Back()
        {
            Page = "测试序列";
            Refresh();
        }
        tools.Add(Key("返回测试序列", () => Guard(Back)), Section($"工程角色 · {roles.Length}"));
        foreach (var item in roles)
        {
            var roleDomain = item.Driver.Domain;
            var button = Row(item.Id + "  ·  " + roleDomain.Title, () => Guard(() => ManageRoles(item.Id)), selected == item);
            button.ToolTipText = item.Driver.Id + "@" + item.Driver.Version;
            tools.Add(button);
        }
        DeviceCatalog catalog;
        try { catalog = DeviceExtensionStore.Local.Read(); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            body.Add(Section("无法读取设备扩展"), Hint(e.Message));
            return;
        }
        var browse = Row("设备目录", () => Guard(() => ManageRoles(browse:true)), selected == null && _newRole == null);
        Decorate(browse, "library");
        tools.Add(ProgramButton("组合设备与环境需求",()=>OpenComposites("角色绑定")),Section("添加模拟设备"), browse);
        var available = new List<(DeviceDomain, DeviceDriver)>();
        var domains = catalog.Available(DeviceAudience.Studio).Where(d => d.Definition != null)
            .DistinctBy(d => d.Interface).Select(d => d.Domain).Concat(SimulationRuntime.Domains).ToArray();
        foreach (var item in domains)
        {
            var first = DeviceAuthor.Drivers(catalog, item).FirstOrDefault();
            if (first == null) continue;
            available.Add((item, first));
            var button = Row("添加 · " + item.Title, () => Guard(() => ManageRoles(driver:first)), _newRole?.Interface == item.Contract.Identity);
            Decorate(button, item == SimulationRuntime.Source ? "supply" : item == SimulationRuntime.Load ? "load" : "instrument");
            tools.Add(button);
        }
        tools.Add(Section("管理"), Row("设备扩展与授权", () => Guard(OpenExtensions)),
            Row("工位与仪器…", () => Guard(ConfigureStations)));
        if (selected == null && _newRole == null)
        {
            board.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            board.Content = new DeviceDirectory(available.ToArray(), pick => Guard(() => ManageRoles(driver:pick)));
            StudioUi.Section(props, "instrument", "添加设备角色");
            props.Add(StudioUi.Text("从目录选择设备，再指定角色标识、驱动版本和默认连接。", 14),
                StudioUi.Text("例如，可将两台直流电压源分别命名为 supply 和 bias。每个工位可以单独映射仪器。", 14, StudioUi.Muted));
            StudioUi.Section(props, "library", "驱动来源");
            props.Add(StudioUi.Text("目录包含内置模拟设备和已授权给 Studio 的驱动。", 14),
                Key("管理设备扩展", () => Guard(OpenExtensions)));
            return;
        }

        body.Add(Row("返回设备目录", () => Guard(() => ManageRoles(browse:true))));
        var driver = selected?.Driver ?? _newRole!;
        var domain = driver.Domain;
        var current = selected ?? new DeviceRole(DeviceAuthor.Suggest(Project, domain), driver, domain.DefaultLink);
        var link = current.Link;
        var choicesForRole = DeviceAuthor.Drivers(catalog, domain);
        var choicesWithPin = choicesForRole.Contains(driver) ? choicesForRole : [driver, ..choicesForRole];
        string LabelFor(DeviceDriver d) => d.Id + "  ·  " + d.Version + "  ·  " + d.Language +
            (choicesForRole.Contains(d) ? "" : "  ·  Studio 不可用");
        body.Add(new TextBlock { Text = (selected == null ? "新建角色  /  " : current.Id + "  /  ") + domain.Title,
                FontSize = 23, Wrap = true },
            new TextBlock { Text = $"{domain.Contract.Identity.Id}    v{domain.Contract.Identity.Version}    ·    {domain.Service!.Alias}",
                Wrap = true, Foreground = Color.FromRgb(0x075FAB) });
        var choice = Options(body, "驱动版本", choicesWithPin.Select(LabelFor).ToArray(), LabelFor(driver));
        choice.Name = "RoleDriver";
        choice.AccessibleName = "驱动版本";
        var digest = Hint("");
        var availability = Hint("");
        body.Add(digest, availability);
        void PreviewDriver()
        {
            if (choice.SelectedIndex < 0) return;
            var pick = choicesWithPin[choice.SelectedIndex];
            digest.Text = "内容摘要    " + pick.Digest;
            string[] errors = DeviceAuthor.Errors(catalog, pick);
            availability.Text = errors.Length == 0 ? "本机 Studio 与 Runner 均可用。" : string.Join("\n", errors);
            availability.Foreground = Color.FromRgb(errors.Length == 0 ? 0x11644Cu : 0x9D412Bu);
        }
        var modelTitle = new TextBlock { Text = "默认型号" };
        var model = new ComboBox { Name = "RoleModel", AccessibleName = "默认型号", Height = 34 };
        var methods = Hint("");
        var methodCount = Section("可用方法");
        body.Add(methodCount,methods);
        string? SelectedModel(DeviceDomain d) => d.Family == null ? null : model.SelectedIndex < 0 ?
            throw new InvalidDataException("请选择默认型号。") : d.Family.Models[model.SelectedIndex].Id;
        void PreviewMethods()
        {
            if (choice.SelectedIndex < 0) return;
            var d = choicesWithPin[choice.SelectedIndex].Domain;
            if (d.Family != null && model.SelectedIndex < 0) return;
            var enabled = d.Available(d.DefaultLink with { Model = SelectedModel(d) });
            methodCount.Text = $"可用方法 · {enabled.Length} / {d.Primitives.Length}";
            methods.Text = string.Join("\n",enabled.Select(p => p.Title + "    " + DriverDraft.Signature(p.Method) +
                (p.Input == null ? "" : p.Options == null ? $"    {p.Minimum} … {p.Maximum} {p.Unit}" :
                    "    " + string.Join("、",p.Options.Select(a => a.Title)))));
        }
        bool switching = false;
        model.SelectionChanged += (_,_) => { if (!switching) PreviewMethods(); };
        if (domain.Cleanup != null)
            body.Add(Hint("写入或开启前登记清理。退出时由宿主关闭并核验状态。"));
        props.Add(Section("角色与默认连接"));
        var id = Field(props, "角色标识", current.Id);
        id.Name = "RoleId";
        props.Add(modelTitle,model);
        var transport = Options(props, "模拟传输", domain.Transports.Select(TransportTitle).ToArray(), TransportTitle(link.Transport));
        transport.Name = "RoleTransport";
        var timeout = Field(props, "超时 (ms)", link.TimeoutMs.ToString(CultureInfo.InvariantCulture));
        timeout.Name = "RoleTimeout";
        var baudTitle = new TextBlock { Text = "波特率" };
        var baud = new TextBox { Name = "RoleBaud", AccessibleName = "波特率", Height = 34,
            Text = link.Baud.ToString(CultureInfo.InvariantCulture) };
        props.Add(baudTitle, baud);
        void TransportChanged() => baud.Visible = baudTitle.Visible =
            transport.SelectedIndex >= 0 && domain.Transports[transport.SelectedIndex] == "uart";
        transport.SelectionChanged += (_, _) => TransportChanged();
        TransportChanged();
        var end = domain.Definition == null && domain.Service == TemperatureProbe.Requirement ? null :
            Options(props, "结束符", domain.Definition == null ? ["LF", "CRLF"] : ["LF"], link.Terminator.ToUpperInvariant());
        if (end != null && domain.Definition != null) end.IsEnabled = false;
        var fault = Options(props, "模拟故障", domain.Faults.Select(DriverWorkspace.Fault).ToArray(), DriverWorkspace.Fault(link.Fault));
        fault.Name = "RoleFault";

        void Change(DeviceRole? updated, bool updateReferences = false)
        {
            var next = DeviceAuthor.Change(Project, selected?.Id, updated, updateReferences);
            if (selected != null && selected.Id != updated?.Id && Stations?.Mappings.Any(m => m.Role == selected.Id) == true)
                throw new InvalidDataException("该角色已绑定工位。请先在工位与仪器中恢复默认配置。");
            _ = StationPlan.ForEditing(next, Stations);
            _newRole = null;
            _browseRoles = false;
            _roleSelection = updated?.Id;
            Edit(next);
            Status = updated == null ? "角色已移除。" : "已绑定 " + updated.Id + "。回到测试序列可从工具箱添加步骤。";
        }
        DeviceRole ReadRole()
        {
            int Integer(TextBox field) => int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int result)
                ? result : throw new InvalidDataException("通信超时和波特率需要填写整数。");
            var pick = choicesWithPin[choice.SelectedIndex];
            var updated = new SimulationLink(domain.Transports[transport.SelectedIndex], Integer(timeout),
                baud.Visible ? Integer(baud) : link.Baud, end?.SelectedIndex == 1 ? "crlf" : "lf", domain.Faults[fault.SelectedIndex])
                { Model = SelectedModel(pick.Domain) };
            return new(id.Text.Trim(), pick, updated) { Waveforms = current.Waveforms };
        }
        void ApplyRole(bool updateReferences)
        {
            var updated = ReadRole();
            DeviceExtensionStore.Local.Read().Authorize(updated.Driver,DeviceAudience.Studio);
            Change(updated, updateReferences);
        }
        if (selected != null)
        {
            if (domain.MaxWaveSlot > 0)
            {
                void OpenWaves(int slot)
                {
                    if (ReadRole() != selected)
                        throw new InvalidDataException("请先应用设备角色更改，再管理波形。");
                    EditWaves(selected.Id,slot);
                }
                var waves = selected.Waveforms ?? [];
                var editWaves = Key("管理任意波…", () => Guard(() => OpenWaves(0)));
                editWaves.Name = "ManageWaves";
                body.Add(Section($"工程任意波 · {waves.Length} / {domain.MaxWaveSlot}"),editWaves);
                foreach (var wave in waves.OrderBy(w => w.Slot))
                    body.Add(Row($"槽 {wave.Slot}   {wave.Name}   ·   {wave.Samples.Length} 点",
                        () => Guard(() => OpenWaves(wave.Slot))));
            }
            var uses = Project.Blocks.Where(b => b.Kind == BlockKind.Device && b.Device == selected.Id).ToArray();
            body.Add(Section($"已引用的步骤 · {uses.Length}"));
            foreach (var block in uses)
                body.Add(Row(block.Title + "    " + block.Id, () => Guard(() => LocateStep(block.Id))));
        }
        var apply = Key(selected == null ? "添加角色" : "应用更改", () => Guard(() => ApplyRole(false)));
        var synchronize = Key("应用并同步更新其他角色", () => Guard(() => ApplyRole(true)));
        var affected = Hint("");
        void UpdateSelection()
        {
            PreviewDriver();
            if (choice.SelectedIndex < 0) return;
            var pick = choicesWithPin[choice.SelectedIndex];
            var family = pick.Domain.Family;
            switching = true;
            modelTitle.Visible = model.Visible = family != null;
            model.Items = family?.Models.Select(m => m.Title + " · " + m.Id).ToArray() ?? [];
            model.SelectedIndex = family == null ? -1 : selected == null ? 0 : Array.FindIndex(family.Models.ToArray(),m => m.Id == link.Model);
            switching = false;
            if (family != null && model.SelectedIndex < 0)
            {
                methodCount.Text = "请选择型号";
                methods.Text = "现有型号不在新驱动中，请在默认型号列表中明确选择。";
            }
            PreviewMethods();
            var other = roles.Where(r => r.Id != selected?.Id && r.Driver.Id == pick.Id && r.Driver != pick)
                .Select(r => r.Id).ToArray();
            synchronize.Visible = affected.Visible = other.Length != 0;
            apply.Visible = !synchronize.Visible;
            affected.Text = $"同一工程只能锁定一个版本。下列角色将一并改用 {pick.Id}@{pick.Version}，各自连接保留。\n" +
                string.Join("、", other);
        }
        props.Add(apply, affected, synchronize);
        choice.SelectionChanged += (_, _) => UpdateSelection();
        UpdateSelection();
        if (selected != null)
            props.Add(Row("移除角色", () => Guard(() => Change(null))));
        props.Add(Hint(domain.Definition == null ? "工位配置可覆盖默认传输与故障。回环 TCP 自动分配端口。" :
            "虚拟 UART，固定 LF。可在工位与仪器中安排每站独立或整机共用。"));
        if (Stations?.Mappings.FirstOrDefault(m => m.Role == selected?.Id && m.Ports.ContainsKey(Station)) is { } mapping)
        {
            var effective = mapping.Connection ?? current.Link;
            props.Add(Hint($"工位 {Station}  ·  {mapping.Resource}  {effective.Model}\n{TransportTitle(effective.Transport)}   {effective.TimeoutMs} ms   {DriverWorkspace.Fault(effective.Fault)}"));
        }
    }

    internal static string TransportTitle(string mode) => mode switch
        { "tcp" => "回环 TCP", "uart" => "虚拟 UART", _ => "内存帧" };
}
