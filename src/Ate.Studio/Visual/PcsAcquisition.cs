using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void PcsAcquisition(PcsPlan plan, PcsCase c, Panel list, Panel props)
    {
        props.Add(Row("编辑点表", () => Guard(() => ShowPcs("点表映射"))),
            Row("查看采集记录", () => Guard(() => ShowPcs("采集记录"))));
        list.Add(Hint($"{c.Id}    {c.Description}    {c.Count} 帧    每帧 {N(c.PeriodMs)} ms"));
        if (Project.Inspections != null)
        {
            list.Add(Section("离线输入"),Hint("检测组件只读取工程记录。可在工况表生成仿真样本，或在采集记录中导入文件。"),
                Row("进入工况表",() => Guard(() => ShowPcs("工况表"))));
            if (c.Input == null)
            {
                list.Add(Hint("未配置点表。原始记录、采样时刻和来源可在采集记录中查看。"));
                return;
            }
        }
        if (c.Input is not { } input)
        {
            list.Add(Hint("请在点表映射页选择协议，设置通道、量程和触发条件并应用。"));
            return;
        }
        string action = input.Poll
            ? $"只读站号 {input.UnitId}   功能码 {input.Function:00}   寄存器 {input.Points.Min(p => p.Address)} 至 {input.Points.Max(p => p.Address + p.Size/2 - 1)}"
            : "仅接收数据，不发指令";
        if (input.Protocol == PcsProtocol.ModbusRtu) action += $"   {input.Baud}   {input.SerialMode}";
        list.Add(Section(ProtocolNames[(int)input.Protocol] + "    " + action),
            Hint($"时钟    {input.TimeBase}    允许偏差 {N(c.PeriodMs * input.TolerancePercent/100)} ms"),
            Hint(input.Trigger == PcsTrigger.Immediate ? "收到首帧开始记录" :
                $"触发    {input.TriggerChannel} {TriggerNames[(int)input.Trigger]} {N(input.Threshold)}    预触发 {input.Before} 帧"),
            Hint($"触发超时 {input.TimeoutMs} ms    响应超时 {input.ReplyMs} ms"));
        const string cols = "1.3*,1.1*,1.25*,*,*,*";
        list.Add(PcsBand(SpecLine(cols,["来源","工程通道","格式","比例","偏置","单位"])));
        foreach (var p in input.Points)
        {
            var m = p.Mapping(input.Protocol);
            list.Add(SpecLine(cols,[m.Source,m.Channel,input.Protocol == PcsProtocol.TimedTcp ? "数值" :
                p.Format + " " + p.Order,N(m.Scale),N(m.Offset),m.Unit]));
        }
        string[] missing = plan.RequiredChannels(c).Except(input.Points.Select(p => p.Channel)).ToArray();
        if (missing.Length > 0) list.Add(Hint("当前点表未覆盖预设通道    " + string.Join("、",missing)));
        if (input.Protocol != PcsProtocol.TimedTcp) list.Add(Hint("接收时间用于检查间隔，硬件同步需另行复核。"));
        if (c.Capture is { } cap)
        {
            list.Add(Section("已有记录    " + cap.Source), Hint(Project.Inspections != null ? "如需更换文件请先移除原记录。" : "如需重新采集请先移除原记录。"));
            return;
        }
        if (Project.Inspections != null) return;
        bool can = input.Protocol == PcsProtocol.SocketCan;
        bool serial = input.Protocol == PcsProtocol.ModbusRtu;
        props.Add(Section("本次连接"));
        var address = Field(props,can ? "CAN 接口名" : serial ? "串口名称" : "设备 IP 地址","");
        var port = can || serial ? null : Field(props,"端口",input.Poll ? "502" : "");
        var display = Hint("采集期间可用工具栏的停止按钮取消。取消或中断不会保存部分记录。");
        list.Add(Section("任务进度"),display);
        void Read(string? path)
        {
            string host = address.Text.Trim();
            int service = port == null ? 0 : Integer(port);
            AcquireRecord(plan,c, token =>
            {
                void Update(PcsProgress state) => _dispatcher.TryPost(() =>
                {
                    if (_stop == null || _stop.Token != token || token.IsCancellationRequested) return;
                    string sample = state.Monitor.HasValue ? $"    {input.TriggerChannel} {state.Monitor:G7}" : "";
                    display.Text = (state.Triggered ? $"采集中    {state.Stored} / {state.Count}" :
                        $"等待触发    已缓存 {state.Stored} / {input.Before}") + $"    {state.TimeMs:G9} ms" + sample;
                    Status = c.Id + "    " + display.Text;
                });
                return path == null ? PcsDevice.Acquire(plan,c,host,service,token,Update) :
                    PcsCan.Replay(plan,c,path,host,token,Update);
            });
        }
        if (can)
            props.Add(Row("回放 CAN 日志", () => Guard(() =>
            {
                if (ChooseCanLog?.Invoke() is { } file) Read(file);
            })));
        var accepted = Options(props, "连接前确认", ["仅预览","已核对端点与点表"], "仅预览");
        props.Add(Key("开始只读采集", () => Guard(() =>
        {
            if (accepted.SelectedIndex != 1) throw new InvalidDataException("请核对接入端点和读取范围");
            accepted.SelectedIndex = 0;
            Read(null);
        })), Hint("连接地址仅用于本次操作。打开工程和运行包均不会连接。"));
    }
}
