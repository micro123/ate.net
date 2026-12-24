using Ate.Instruments.Fy3900;
using Ate.Bench.Fy3900Direct;
using Ate.Instruments.Zus;
using Ate.Visual;

if (args is not (["probe", _, _] or ["replay", _, _] or ["replay", _, _, _] or ["run", _, _, _] or ["run", _, _, _, _]))
{
    Console.Error.WriteLine("只读连接与核对    probe <串口> <示波器地址>\n" +
        "复算已保存的各组  replay <采集目录> <新目录>\n" +
        "仅回放初始接线    replay <ch3.wfm> <ch4.wfm> <新目录>\n" +
        "切换实机输出      run <串口> <示波器地址> <新目录> [方案.json]");
    return 2;
}

using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(3));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    if (args is ["probe", var port, var host])
    {
        var snapshot = await DirectPlan.ReadAsync(Fy3900Driver.Serial(port), new ZusScope(host), stop.Token);
        var panel = snapshot.Generator;
        Console.WriteLine($"{panel.Output.Identity.ReportedModel}    {snapshot.Scope.Model}    CH3 + CH4");
        Console.WriteLine($"占空设定 {panel.Duty1}% / {panel.Duty2}%");
        WaveTiming? Read(ZusCapture capture)
        {
            var wave = capture.Waveform;
            var timing = WaveTiming.Measure(wave.Samples.Span, wave.SampleRateHz, wave.Statistics, stop.Token);
            Console.WriteLine($"CH{capture.Channel.Number}    {timing?.FrequencyHz / 1000:0.#####} kHz    {wave.Statistics.PeakToPeak:0.####} Vpp    {timing?.DutyCyclePercent:0.##}%");
            return timing;
        }
        DirectPlan.Default().Bind(panel).CheckPreview(snapshot.Pair, Read(snapshot.Pair.First), Read(snapshot.Pair.Second));
        Console.WriteLine("双路初始波形通过默认方案预检。未写入仪器。");
        return 0;
    }
    bool all = args is ["replay", _, _];
    string directory = Path.GetFullPath(all ? args[2] : args[3]);
    if (Path.Exists(directory)) throw new IOException("输出目录已存在，请改用新目录。");
    var plan = all ? DirectPlan.Load(Path.Combine(args[1], "plan.json")) :
        args.Length == 5 ? DirectPlan.Load(args[4]) : DirectPlan.Default();
    Directory.CreateDirectory(directory);
    DirectReplay replay;
    if (args[0] == "replay")
    {
        plan.Save(directory);
        replay = new(plan, directory);
        for (int group = 0; group <= (all ? plan.Groups.Length : 0); group++)
        {
            string FileFor(int ch) => all ? Path.Combine(args[1], $"g{group}ch{ch}.wfm") : args[ch - 2];
            await replay.AddAsync(group, group == 0 ? plan.Baseline.Settings : plan.Groups[group - 1],
                await ZusWaveform.OpenAsync(FileFor(3), stop.Token), await ZusWaveform.OpenAsync(FileFor(4), stop.Token), stop.Token);
        }
    }
    else
    {
        replay = await plan.AcquireAsync(Fy3900Driver.Serial(args[1]), new ZusScope(args[2]), directory, stop.Token,
            progress: p =>
            {
                if (p.Stage == DirectStage.Restored) Console.WriteLine("信号源两路已恢复，逐项回读一致。");
            });
    }
    return await replay.EvaluateAsync(stop.Token) ? 0 : 1;
}
catch (Exception error)
{
    Console.Error.WriteLine("未完成    " + error.Message);
    return 2;
}
