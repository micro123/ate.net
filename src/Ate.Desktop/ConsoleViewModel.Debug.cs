using SimpleSharp.Gui.Mvvm;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;
using SimpleSharp.TestEngine.ScpiSimulation;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private static readonly string[] Meters = ["meter-ab", "meter-c", "meter-d"];
    private int _unit, _meter;
    private TestRun? _debugRun;
    private Guid? _debugFrame;
    private ScpiSimulationFault _fault;
    [Observable] private bool _debugOpen;
    [Observable] private bool _paused;
    [Observable] private string _debugStation = "工位 A";
    [Observable] private string _debugChannel = "电压  /  meter-ab";
    [Observable] private string _debugFault = "正常仿真";
    [Observable] private string _debugStatus = "选择工位和电压通道。每次运行先连接并自检。";
    [Observable] private string _debugLog = "";
    public TestRunResult? DebugResult { get; private set; }

    [Command] private void Devices()
    {
        HideKeyboard?.Invoke();
        DebugOpen = true;
    }
    [Command] private void LeaveDebug() { if (!Busy) DebugOpen = false; }
    [Command] private void NextStation()
    {
        _unit = (_unit + 1) % _stations.Length;
        DebugStation = "工位 " + _stations[_unit].Id;
        _meter = Math.Max(_unit - 1, 0);
        DebugChannel = "电压  /  " + Meters[_meter];
    }
    [Command] private void NextChannel()
    {
        _meter = (_meter + 1) % Meters.Length;
        DebugChannel = "电压  /  " + Meters[_meter];
    }
    [Command] private void NextFault()
    {
        (_fault, DebugFault) = _fault switch
        {
            ScpiSimulationFault.None => (ScpiSimulationFault.Disconnect, "断线仿真"),
            ScpiSimulationFault.Disconnect => (ScpiSimulationFault.Timeout, "超时仿真"),
            ScpiSimulationFault.Timeout => (ScpiSimulationFault.MalformedBlock, "波形帧错误"),
            ScpiSimulationFault.MalformedBlock => (ScpiSimulationFault.NonFinite, "无效采样"),
            _ => (ScpiSimulationFault.None, "正常仿真")
        };
        if (_fault != ScpiSimulationFault.None) { _meter = 1; DebugChannel = "电压  /  meter-c"; }
    }

    [Command] private void CheckDevice() => BeginDebug(DebugMode.Check);
    [Command] private void BreakRun() => BeginDebug(DebugMode.Break);
    [Command] private void CaptureOnly() => BeginDebug(DebugMode.Capture);
    [Command] private void StepFrame() => Resume(true);
    [Command] private void ContinueRun() => Resume(false);

    private void Resume(bool step)
    {
        if (!Paused || _debugRun == null || _debugFrame == null) return;
        try
        {
            if (step) _debugRun.StepInto(_debugFrame.Value);
            else _debugRun.Continue();
            DebugStatus = "运行中…";
            Paused = false;
        }
        catch (InvalidOperationException error) { DebugStatus = error.Message; }
    }

    private enum DebugMode { Check, Break, Capture }
    private void BeginDebug(DebugMode mode)
    {
        if (!DebugOpen || Busy) return;
        if (_meter != 1 && _fault != ScpiSimulationFault.None)
        { DebugStatus = "故障注入仅支持 meter-c，请切换电压通道。"; return; }
        Busy = CanStop = true;
        DebugStatus = "正在连接并检查仿真设备…";
        DebugLog = "";
        DebugResult = null;
        _cancel = new();
        var token = _cancel.Token;
        string station = _stations[_unit].Id, meter = Meters[_meter];
        var fault = _fault;
        var program = _catalogState.Active;
        Pending = Task.Run(async () =>
        {
            var log = new List<string>();
            TestRunResult? result = null;
            string status;
            try
            {
                string directory = Path.Combine(_storage, Guid.NewGuid().ToString("N"));
                await using var ws = new ScpiSimulationWorkspace(directory, fault);
                ws.Rack.RequireThreeMeters = false;
                ws.Registry.Register(ScpiTestSteps.Operation("bench.selftest", 1, "meter", ScpiSimulationWorkspace.SelfTest));
                var plan = ProgramCatalog.Prepare(ws, program);
                await SimulatedLoad.ConnectAsync(ws, program, token, debugStation: station, debugMeter: meter);
                var device = ws.Host.Devices.Snapshot().Single(d => d.Id == meter);
                if (device.Identity?.Simulation != true) throw new InvalidDataException("未确认仿真身份。");
                log.Add($"{station}   电压 → {device.Identity.PhysicalId}   连接代次 {device.Generation}");
                var self = ScpiTestSteps.SubmitDiagnostic(ws.Host, ws.Registry, station, "bench.selftest", cancellationToken: token);
                result = await self.Completion;
                if (result.State != TestRunState.Completed ||
                    !result.Steps.Any(s => s.Outputs.TryGetValue("passed", out var value) && value.Boolean))
                    throw new InvalidOperationException("仪表自检未通过。");
                log.Add("仪表自检通过    " + program.Program.Label);
                if (mode != DebugMode.Check)
                {
                    var run = mode == DebugMode.Capture
                        ? ws.Host.SubmitDebugSelection(station, "DEBUG-" + station, plan, new("main/capture"), cancellationToken: token)
                        : ws.Host.Submit(station, "DEBUG-" + station, plan, cancellationToken: token,
                            options: new(Purpose: TestRunPurpose.LiveDebug, Debug: new(Breakpoints: [new("main/statistics")])));
                    Guid? last = null;
                    while (!run.Completion.IsCompleted)
                    {
                        var snapshot = run.Snapshot();
                        if (snapshot.DebugState == TestDebugState.Paused && snapshot.DebugFrames?.FirstOrDefault() is { } frame &&
                            frame.FrameId != last)
                        {
                            last = frame.FrameId;
                            var text = string.Join(Environment.NewLine, log.Concat(snapshot.Steps.Select(Timing)));
                            _dispatcher.TryPost(() =>
                            {
                                _debugRun = run;
                                _debugFrame = frame.FrameId;
                                Paused = true;
                                DebugLog = text;
                                DebugStatus = $"暂停于  {frame.Invocation.StepPath}   {frame.Boundary}";
                            });
                        }
                        await Task.WhenAny(run.Completion, Task.Delay(35));
                    }
                    result = await run.Completion;
                }
                log.AddRange(result.Steps.Select(Timing));
                log.AddRange(result.Errors);
                log.AddRange(ws.Rack.Trace.TakeLast(16));
                if (!ws.Rack.AllDutsOff || ws.Rack.SharedOverlap) throw new InvalidOperationException("仿真资源检查未通过。");
                status = $"{result.Purpose}    {result.State}    {result.Verdict}    记录已写入历史";
            }
            catch (Exception error)
            {
                status = token.IsCancellationRequested ? "已取消调试" : "调试未完成，请查看日志。";
                log.Add(error.Message);
            }
            _dispatcher.TryPost(() =>
            {
                DebugLog = string.Join(Environment.NewLine, log);
                DebugStatus = status;
                DebugResult = result;
                _debugRun = null;
                _debugFrame = null;
                Paused = Busy = CanStop = false;
                _cancel?.Dispose();
                _cancel = null;
            });
        });
    }

    private static string Timing(TestStepResult step)
    {
        var name = step.Invocation.StepPath.Split('/')[^1];
        string label = name switch
        {
            "power" => "模拟上电", "readback" => "电压读回", "waveform" => "波形采集",
            "statistics" => "RMS 统计", "load" => "模拟负载",
            _ => Metric.All.FirstOrDefault(m => m.Step == name)?.Label ?? name
        };
        string state = step.State != TestStepState.Completed ? step.State.ToString() :
            step.Verdict switch { TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", _ => "完成" };
        label = step.Outputs.GetValueOrDefault("label")?.Text ?? label;
        if (step.Outputs.TryGetValue("resource", out var resource))
            return $"{label}    {state}    {step.Elapsed.TotalMilliseconds:F1} ms    {resource.Text} / {step.Outputs["channel"].Text}    等待 {step.Outputs["waitMs"].Number:F2} ms";
        return $"{label}      {state}      {step.Elapsed.TotalMilliseconds:F1} ms";
    }
}
