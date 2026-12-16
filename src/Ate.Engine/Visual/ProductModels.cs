using Ate.Scripts;

namespace Ate.Visual;

public static class ProductModels
{
    public sealed record Probe(string Title, string Unit, double Low, double High, Func<double, double, bool, double> Read);
    public sealed record Model(string Id, string Name, string Prefix, string Points, string Unit, Probe[] Probes);

    // Arguments are the sweep point, the configured channel/load, and simulated fault injection.
    private static double AudioGain(double hz, double channel, bool fault) =>
        20 - 10 * Math.Log10(1 + Math.Pow(hz / 40000, 2)) - (channel == 2 ? fault ? 3 : .1 : 0);

    public static readonly Model[] All =
    [
        new("Converter", "直流变换器", "PWR-", "9,12,15", "V", [
            new("输出电压", "V", 4.94, 5.06, (vin, load, fault) => 5 + .002 * (vin - 12) - load * (fault ? .2 : .03)),
            new("转换效率", "%", 85, 98, (vin, load, _) => 100 * (5 * load) / (5 * load + .32 + .001 * vin)),
            new("纹波峰峰值", "mV", 0, 40, (vin, load, _) => vin * load + 10),
            new("启动时间", "ms", 0, 20, (vin, _, _) => 120 / vin)]),
        new("Temperature", "温度采集", "TMP-", "-20,0,50,100", "°C", [
            new("校准误差", "°C", -.25, .25, (t, ch, fault) => Math.Round((t + .12 * ch) * 10) / 10 - .12 * ch - t + (fault ? .5 : 0)),
            new("线性偏差", "°C", -.15, .15, (t, ch, _) => .000005 * t * t * ch),
            new("通信应答", "次", 1, 1, (_, _, _) => 1),
            new("响应时间", "ms", 0, 80, (t, ch, _) => 30 + ch + Math.Abs(t) * .15)]),
        new("DigitalIO", "数字 IO 板", "DIO-", "0,1,2,3", "位", [
            new("回环误码", "位", 0, 0, (bit, _, fault) => fault && bit == 2 ? 1 : 0),
            new("通道映射偏差", "位", 0, 0, (bit, _, _) => Math.Log2(1 << (int)bit) - bit),
            new("传播延时", "µs", 0, 8, (bit, _, _) => 2 + bit * .25),
            new("继电器响应", "ms", 0, 20, (bit, _, _) => 8 + bit)]),
        new("Amplifier", "音频放大器", "AMP-", "100,1000,10000", "Hz", [
            new("频响增益", "dB", 19, 21, AudioGain),
            new("声道差", "dB", 0, .5, (hz, _, fault) => Math.Abs(AudioGain(hz, 1, fault) - AudioGain(hz, 2, fault))),
            new("总谐波失真", "%", 0, .5, (hz, _, _) => 100 * Math.Sqrt(.001 * .001 + Math.Pow(hz / 1e7, 2))),
            new("信噪比", "dB", 80, 120, (hz, ch, fault) => AudioGain(hz, ch, fault) - 20 * Math.Log10(.0005))])
    ];

    internal static Probe Resolve(string model, Block b)
    {
        var probe = All.SingleOrDefault(m => m.Id == model)?.Probes.FirstOrDefault(p => p.Title == b.Values);
        if (probe == null || probe.Unit != b.Unit || b.Input == "") throw new InvalidDataException(b.Title + " 模型或输入无效");
        return probe;
    }

    public static double[] Channels(Model model) =>
        model.Id switch { "Converter" => [.5, 1], "DigitalIO" => [1], _ => [1, 2] };

    public static VisualProject Create(Model model)
    {
        var steps = new List<Block> { new("points", BlockKind.Sweep, "扫描点", Unit: model.Unit, Values: model.Points) };
        foreach (double ch in Channels(model))
        {
            string group = "g" + steps.Count;
            string label = model.Id == "Converter" ? FormattableString.Invariant($"负载 {ch} A") : $"通道 {ch}";
            steps.Add(new(group, BlockKind.Group, label, "points"));
            foreach (var p in model.Probes)
            {
                string id = "m" + steps.Count;
                steps.Add(new(id, BlockKind.Probe, p.Title, group, "points", ch, Unit: p.Unit, Values: p.Title));
                steps.Add(new("c" + id, BlockKind.Check, label + " " + p.Title, group, id, Low: p.Low, High: p.High, Unit: p.Unit));
            }
        }
        return Empty(model) with { Name = model.Id, Blocks = [..steps] };
    }

    public static VisualProject Empty(Model model) => new(model.Id + "-Custom", [])
        {
            Model = model.Id, Template = ReportTemplate.Default,
            Operator = OperatorPlan.Default with { Caption = model.Name, Prefix = model.Prefix, Unique = true,
                Review = true, Checks = ["确认产品型号和接线"] }
        };
}
