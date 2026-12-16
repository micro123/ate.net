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
        var list = new Panel { Padding = new(12), Spacing = 4 };
        board.Content = list;
        list.Add(Section("模拟仪器    /    通道    /    命令    /    换算"));
        foreach (var item in Project.Devices)
            list.Add(Row($"{item.Id}     {item.Channel}     {item.Command}     × {N(item.Scale)} + {N(item.Offset)}",
                () => { _instrument = item.Id; Refresh(); }, item.Id == _instrument));
        if ((Project.Devices.FirstOrDefault(d => d.Id == _instrument) ?? Project.Devices.FirstOrDefault()) is not { } device) return;
        props.Add(Section(device.Id));
        string[] channels = ["CH1", "CH2"];
        var channel = Options(props, "通道", channels, device.Channel);
        var resource = Field(props, "资源名", device.Resource);
        var command = Field(props, "模拟命令", device.Command);
        var scale = Field(props, "比例", N(device.Scale));
        var offset = Field(props, "偏移", N(device.Offset));
        Instrument Draft() => device with { Resource = resource.Text.Trim(), Channel = channels[channel.SelectedIndex], Command = command.Text,
            Scale = Number(scale), Offset = Number(offset) };
        props.Add(Key("应用配置", () => Guard(() => Edit(Project with
        {
            Devices = Project.Devices.Select(d => d == device ? Draft() : d).ToArray()
        }))));
        var raw = Field(props, "模拟输入", N(Project.Nominal));
        props.Add(Key("手动试读", () => Guard(() =>
        {
            var d = Draft();
            Log.Write("试读", $"{d.Id}   {d.Channel}   {d.Command}    {SimDriver.ConvertValue(d, Number(raw)):G7}", Station);
        })), Row("删除仪器", () => Guard(() => Edit(Project with { Devices = Project.Devices.Where(d => d != device).ToArray() }))));
    }
}
