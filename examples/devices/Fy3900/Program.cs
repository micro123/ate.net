using Ate.Instruments.Fy3900;

if (args is not (["--port", _] or ["--port", _, "--model", _]))
{
    Console.Error.WriteLine("用法  --port <串口> [--model FY3900Pro-30M]");
    return 2;
}

try
{
    var profile = Fy3900Driver.Serial(args[1]);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var snapshot = await Fy3900Driver.ReadAsync(profile, args.Length == 4 ? args[3] : null, timeout.Token);
    string variant = snapshot.Identity.Pro switch
    {
        ProIdentification.Reported => "Pro（设备回报）",
        ProIdentification.Configured => "Pro（本地指定，设备未注明）",
        _ => "未区分普通版与 Pro"
    };
    Console.WriteLine($"UMO  {snapshot.Identity.ReportedModel}  ·  {variant}");
    Show("CH1", snapshot.Ch1);
    Show("CH2", snapshot.Ch2);
    return 0;
}
catch (Exception error)
{
    string reason = error is OperationCanceledException ? "已超过整次查询的时限。" : error.Message;
    Console.Error.WriteLine($"FY3900 只读查询失败，{reason}");
    return 1;
}

static void Show(string channel, Fy3900Channel state)
{
    string wave = state.WaveformCode switch
    {
        0 => "正弦波", 1 => "矩形波", _ => $"波形码 {state.WaveformCode}"
    };
    Console.WriteLine($"{channel}  {(state.Enabled ? "已开启" : "已关闭")}  {wave}  " +
        $"{state.FrequencyHz:0.######} Hz  {state.PeakToPeakV:0.####} Vpp  偏置 {state.OffsetV:0.###} V");
}
