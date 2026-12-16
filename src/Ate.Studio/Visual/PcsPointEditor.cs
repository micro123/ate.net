using System.Globalization;
using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string?,string?>? ChoosePointFile;
    internal Func<string?>? ChooseCanLog;
    private static readonly string[] ProtocolNames = ["TCP 时间戳流","Modbus TCP","Modbus RTU","经典 CAN"];
    private static readonly string[] TriggerNames = ["立即","上升沿","下降沿","大于等于","小于等于","等于"];

    private void PcsPointEditor(PcsPlan plan, PcsCase c, Panel list, Panel props)
    {
        var existing = c.Input;
        bool locked = c.Capture?.Timing != null;
        if (locked) list.Add(Hint("此点表已绑定采集记录。如需改动，请先移除原记录。"));
        var required = plan.RequiredChannels(c);
        var source = Options(props, "接入协议", ProtocolNames, ProtocolNames[(int)(existing?.Protocol ?? 0)]);
        source.IsEnabled = !locked;
        var container = new Border();
        list.Add(container);
        Func<PcsInput> read = null!;
        void Draw()
        {
            var protocol = (PcsProtocol)source.SelectedIndex;
            var initial = existing?.Protocol == protocol ? existing : null;
            var config = initial ?? new PcsInput(protocol, []) { TolerancePercent = protocol == PcsProtocol.TimedTcp ? .001 : 10 };
            bool can = protocol == PcsProtocol.SocketCan, timed = protocol == PcsProtocol.TimedTcp;
            var panel = new Panel { Spacing = 4, IsEnabled = !locked };
            container.Child = panel;
            TextBox Box(string text) => new() { Text = text, Height = 32 };
            var clock = Box(config.Clock);
            var station = Box(N(config.UnitId));
            var function = PcsChoice(["03 保持寄存器","04 输入寄存器"], config.Function == 3 ? "03 保持寄存器" : "04 输入寄存器");
            var baud = Box(N(config.Baud));
            var mode = PcsChoice(["8N1","8E1","8O1","8N2"], config.SerialMode);
            const string cols = "106,*,106,*";
            if (config.Poll)
            {
                panel.Add(Hint("零基寄存器地址。一次读取首尾地址间的整块寄存器，含间隔。仅允许 03 和 04。"),
                    PcsLine(cols,PcsCell("从站地址"),station,PcsCell("功能码"),function));
                if (protocol == PcsProtocol.ModbusRtu)
                    panel.Add(PcsLine(cols,PcsCell("波特率"),baud,PcsCell("串口格式"),mode));
            }
            else if (can)
                panel.Add(Hint("经典 CAN，十六进制 ID 填 3 位或 8 位。起始字节从 0 计。每组各 ID 一帧，按首帧接收时刻对齐。"));
            else
                panel.Add(Hint("每行依次发送毫秒时间戳、数据列 1、数据列 2 等，英文逗号分隔，无表头。"),
                    PcsLine("106,*", PcsCell("设备时钟"),clock));
            var tolerance = Box(N(config.TolerancePercent));
            var trigger = PcsChoice(TriggerNames, TriggerNames[(int)config.Trigger]);
            var threshold = Box(N(config.Threshold));
            string[] channels = PcsCapture.Channels.Keys.ToArray();
            var monitor = PcsChoice(channels,config.TriggerChannel.Length == 0 ? required.FirstOrDefault() ?? "" : config.TriggerChannel);
            var before = Box(N(config.Before));
            var timeout = Box(N(config.TimeoutMs));
            var wait = Box(N(config.ReplyMs));
            panel.Add(Section("通道与换算    工程值 = 原值 × 比例 + 偏置"),
                Hint("选择“移除”后应用点表即可删行。地址、量纲与通信参数请核对设备说明。"));
            string columns = timed ? "2*,*,*,*" : can ? "1.5*,1.35*,.85*,1.1*,1.1*,*,*" : "1.55*,*,1.1*,1.1*,*,*";
            panel.Add(PcsBand(SpecLine(columns, timed ? ["工程通道","数据列","比例","偏置"] :
                can ? ["工程通道","帧 ID","字节","格式","字序","比例","偏置"] : ["工程通道","地址","格式","字序","比例","偏置"])));
            var lines = new Panel { Spacing = 2 };
            panel.Add(lines);
            var points = new List<Func<PcsPoint?>>();
            string[] labels = ["移除", ..channels.Select(k => k + "  " + PcsCapture.Channels[k])];
            string[] formats = [..PcsPoint.Formats.Except(["Bit"]), ..Enumerable.Range(0,16).Select(i => "Bit " + i)];
            void Add(PcsPoint p, bool mapped)
            {
                if (points.Count == 48) throw new InvalidDataException("每组最多 48 路，请先应用修改");
                var channel = PcsChoice(labels, labels[Array.IndexOf(channels,p.Channel)+1]);
                var address = Box(mapped || timed ? N(timed ? p.Address+1 : p.Address) : "");
                var frame = Box(mapped ? p.CanId.ToString(p.Extended ? "X8" : "X3") : "");
                var format = PcsChoice(formats,p.Format == "Bit" ? "Bit " + p.Bit : p.Format);
                var order = PcsChoice(PcsPoint.Orders,p.Order);
                var scale = Box(N(p.Scale));
                var offset = Box(N(p.Offset));
                lines.Add(timed ? PcsLine(columns, channel,address,scale,offset) :
                    can ? PcsLine(columns,channel,frame,address,format,order,scale,offset) :
                    PcsLine(columns,channel,address,format,order,scale,offset));
                points.Add(() =>
                {
                    if (channel.SelectedIndex == 0) return null;
                    string id = frame.Text.Trim();
                    if (can && id.Length is not (3 or 8)) throw new InvalidDataException("CAN ID 填 3 或 8 位十六进制");
                    string type = formats[format.SelectedIndex];
                    bool bit = type.StartsWith("Bit");
                    return new(channels[channel.SelectedIndex-1], Integer(address) - (timed ? 1 : 0),
                        bit ? "Bit" : type, PcsPoint.Orders[order.SelectedIndex], Number(scale), Number(offset),
                        can ? uint.Parse(id,NumberStyles.HexNumber,CultureInfo.InvariantCulture) : 0, can && id.Length == 8,
                        bit ? int.Parse(type.AsSpan(4),CultureInfo.InvariantCulture) : 0);
                });
            }
            if (initial != null) foreach (var p in initial.Points) Add(p, true);
            else foreach (string key in required.Length == 0 ? ["Run","Pac"] : required) Add(new(key,points.Count), false);
            panel.Add(Row("＋  添加通道", () => Guard(() => Add(new("Pac",points.Count),false))),
                Section("触发与时基    " + c.Count + " 帧    周期 " + N(c.PeriodMs) + " ms"),
                PcsLine(cols, PcsCell("触发方式"),trigger,PcsCell("触发通道"),monitor),
                PcsLine(cols, PcsCell("触发值"),threshold,PcsCell("预触发点数"),before),
                PcsLine(cols, PcsCell("等待触发 ms"),timeout,PcsCell("响应超时 ms"),wait),
                PcsLine(cols, PcsCell("时基容差 %"),tolerance,PcsCell("偏差基准"),PcsCell("一个记录周期")));
            void Update()
            {
                monitor.IsEnabled = threshold.IsEnabled = before.IsEnabled = trigger.SelectedIndex != 0;
            }
            trigger.SelectionChanged += (_,_) => Update();
            Update();
            read = () =>
            {
                var result = config with
                {
                    Points = points.Select(p => p()).OfType<PcsPoint>().ToArray(), Clock = clock.Text.Trim(),
                    UnitId = Integer(station), Function = 3 + function.SelectedIndex, Baud = Integer(baud),
                    SerialMode = (string)mode.SelectedItem!, Trigger = (PcsTrigger)trigger.SelectedIndex,
                    TriggerChannel = trigger.SelectedIndex == 0 ? "" : channels[monitor.SelectedIndex],
                    Threshold = trigger.SelectedIndex == 0 ? 0 : Number(threshold),
                    Before = trigger.SelectedIndex == 0 ? 0 : Integer(before), TimeoutMs = Integer(timeout),
                    ReplyMs = Integer(wait), TolerancePercent = Number(tolerance)
                };
                result.Validate(c);
                return result;
            };
        }
        Draw();
        ChangePcsSelection(source, _ => Draw());
        if (!locked)
        {
            props.Add(Key("应用点表", () => Guard(() =>
            {
                SetCase(plan,c,c with { Input = read() });
                Status = c.Id + " 点表已更新";
            })), Row("导入点表", () => Guard(() =>
            {
                if (ChoosePointFile?.Invoke(null) is { } file)
                    SetCase(plan,c,c with { Input = PcsInput.Read(file,c) });
            })));
        }
        if (existing != null)
        {
            props.Add(Row("导出已应用点表", () => Guard(() =>
            {
                if (ChoosePointFile?.Invoke(c.Id + "-points.json") is { } file) existing.Export(file,c);
            })));
            int count = plan.Cases.Count(x => x.Item == c.Item && x.Input == null && x.Capture == null);
            if (count > 0) props.Add(Row($"复用到 {count} 个空白工况", () => Guard(() =>
                Edit(Project with { Pcs = plan with { Cases = plan.Cases.Select(x =>
                    x.Item == c.Item && x.Input == null && x.Capture == null ? x with { Input = existing } : x).ToArray() } }))));
            if (!locked) props.Add(Row("移除点表", () => Guard(() => SetCase(plan,c,c with { Input = null }))));
        }
        props.Add(Section("当前工况"), Hint(c.Id + "    " + c.Description),
            Hint(required.Length == 0 ? "可添加状态、告警或实测通道。" : "建议通道  " + string.Join("、",required)),
            Hint("切换协议或离开前请先应用修改。点表文件只保存映射和时序参数。"),
            Row("进入设备采集", () => Guard(() => ShowPcs("设备采集"))));
    }

    private static int Integer(TextBox field) => int.TryParse(field.Text,NumberStyles.Integer,CultureInfo.InvariantCulture,out int value)
        ? value : throw new InvalidDataException("请补齐地址、超时、预触发点数等整数字段");
}
