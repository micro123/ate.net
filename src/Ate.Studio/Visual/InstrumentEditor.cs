using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private string _instrument = "";
    private void Instruments(Panel tools, ScrollViewer board, Panel props)
    {
        foreach (string kind in new[] { "电源", "负载", "电压表" })
            tools.Add(Row("+  模拟" + kind, () => Guard(() =>
            {
                _instrument = Enumerable.Range(1, Project.Devices.Length + 1).Select(n => kind + n)
                    .First(id => Project.Devices.All(d => d.Id != id));
                Instrument device = new(_instrument, kind, "CH1", SimDriver.Command(kind), Resource: _instrument);
                Edit(Project with { Devices = [..Project.Devices, device] });
            })));
        tools.Add(Row("工位与仪器", () => Guard(ConfigureStations)));
        var list = new EditorList(Page) { Padding = new(12), Spacing = 4 };
        list.Show(board);
        list.Add(Section("模拟仪器    /    通道    /    命令    /    换算"));
        foreach (var item in Project.Devices)
            list.Add(Row($"{item.Id}     {item.Channel}     {item.Command}     × {N(item.Scale)} + {N(item.Offset)}",
                () => { _instrument = item.Id; Refresh(); }, item.Id == _instrument));
        if ((Project.Devices.FirstOrDefault(d => d.Id == _instrument) ?? Project.Devices.FirstOrDefault()) is not { } device) return;
        props.Add(Section(device.Id));
        var channels = Enumerable.Range(1, 32).Select(i => "CH" + i).Append(device.Channel).Distinct().ToArray();
        var channel = Options(props, "通道", channels, device.Channel);
        var resource = Field(props, "资源名", device.Resource);
        var command = Field(props, "模拟命令", device.Command);
        var templates = new[] { SimDriver.Command(device.Kind), SimDriver.ChannelCommand(device.Kind) };
        var preset = Options(props, "命令模板", ["简写", "指定通道"], device.Command == templates[1] ? "指定通道" : "简写");
        preset.SelectionChanged += (_, _) => command.Text = templates[preset.SelectedIndex];
        var link = device.Link ?? new();
        var ending = Options(props, "行尾", ["LF", "CRLF"], link.Ending);
        var response = Options(props, "响应格式", ["数值", "数值与单位", "通道,数值,单位"], link.Response);
        var delay = Field(props, "响应延时 (ms)", link.DelayMs.ToString());
        var timeout = Field(props, "超时 (ms)", link.TimeoutMs.ToString());
        var scale = Field(props, "比例", N(device.Scale));
        var offset = Field(props, "偏移", N(device.Offset));
        Instrument Draft()
        {
            var settings = new SimLink((string)ending.SelectedItem!, (string)response.SelectedItem!,
                int.Parse(delay.Text), int.Parse(timeout.Text));
            return device with { Resource = resource.Text.Trim(), Channel = channels[channel.SelectedIndex],
                Command = command.Text.Trim(), Scale = Number(scale), Offset = Number(offset),
                Link = settings == new SimLink() ? null : settings };
        }
        props.Add(Key("应用配置", () => Guard(() => Edit(Project with
        {
            Devices = Project.Devices.Select(d => d == device ? Draft() : d).ToArray()
        }))));
        props.Add(Row("删除仪器", () => Guard(() => Edit(Project with { Devices = Project.Devices.Where(d => d != device).ToArray() }))));
        list.Add(Section("驱动调试    ·    仅读取模拟数据，不连接真实仪器"));
        Instrument Effective(Instrument draft)
        {
            if (Stations == null) return draft;
            var port = StationPlan.For(Project, Stations).Port(Station, draft.Id);
            return port is { Capacity: > 0 } ? port.Bind(draft) : draft;
        }
        if (Stations?.Mappings.FirstOrDefault(m => m.Role == device.Id && m.Ports.ContainsKey(Station)) is { } mapping)
            list.Add(Section($"工位 {Station}    ·    {mapping.Resource} / CH{mapping.Ports[Station]}    ·    台架分配优先"));
        var raw = Field(list, "模拟输入", N(Project.Nominal));
        var payload = Field(list, "响应文本", "");
        list.Add(Key("手动试读", () => Guard(() =>
        {
            var d = Effective(Draft());
            var exchange = SimDriver.Exchange(d, Number(raw));
            if (d.Link is { } settings && settings.DelayMs > settings.TimeoutMs)
                throw new TimeoutException($"{d.Id} 模拟响应超时");
            payload.Text = exchange.Response.TrimEnd();
            Log.Write("试读", $"{d.Id}   {d.Channel}   TX {exchange.Request.TrimEnd()}   RX {payload.Text}   " +
                $"换算 {exchange.Value:G7}    {d.Link?.Ending ?? "LF"}   {d.Link?.DelayMs ?? 0} ms", Station);
        })), Row("解析响应", () => Guard(() =>
        {
            var d = Effective(Draft());
            Log.Write("试读", $"{d.Id}   RX {payload.Text}   换算 {SimDriver.Parse(d, payload.Text):G7}", Station);
        })));
        Status = "试读和解析使用当前表单。应用配置后，仿真和运行包将使用这些参数。";
    }
}
