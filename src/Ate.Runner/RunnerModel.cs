using System.Diagnostics;
using Ate.Scripts;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Mvvm;
using SimpleSharp.TestEngine;

namespace Ate.Runner;

public sealed partial class RunnerModel(IUiDispatcher dispatcher, string storage) : ObservableObject
{
    private RunPackage? _package;
    private CancellationTokenSource? _stop;
    private string? _reports;
    public Func<string?>? SelectPackage { get; set; }
    public Task Pending { get; private set; } = Task.CompletedTask;
    [Observable] private bool _running;
    [Observable] private bool _loaded;
    [Observable] private bool _canReport;
    [Observable] private bool _finished;
    [Observable] private string _title = "尚未装载运行包";
    [Observable] private string _info = "请选择由 ATE.NET Studio 导出的 .atepkg 文件。";
    [Observable] private string _serialA = "";
    [Observable] private string _serialB = "";
    [Observable] private string _serialC = "";
    [Observable] private string _serialD = "";
    [Observable] private string _stateA = "等待";
    [Observable] private string _stateB = "等待";
    [Observable] private string _stateC = "等待";
    [Observable] private string _stateD = "等待";
    [Observable] private string _status = "仅装载可信的本地仿真工程。";
    [Observable] private string _details = "";

    [Command] private void Browse()
    {
        if (Running) return;
        try { if (SelectPackage?.Invoke() is { } path) Load(path); }
        catch (Exception e) { Status = e.Message; }
    }

    public void Load(string path)
    {
        if (Running) return;
        Loaded = CanReport = Finished = false;
        SerialA = SerialB = SerialC = SerialD = "";
        _package = null;
        _reports = null;
        Title = "尚未装载运行包";
        Info = Details = "";
        StateA = StateB = StateC = StateD = "等待";
        try
        {
            _package = RunPackage.Open(path);
            var release = _package.Release;
            Title = $"{release.Name}    /    v{release.Version}";
            Info = $"{Path.GetFileName(path)}    ·    SHA-256  {release.Digest[..16]}…";
            Details = release.Source.Lab is { } lab ? LabPlan.Parse(lab).Tree() : "三文件脚本工程";
            Loaded = true;
            Status = "请确认工程版本，输入四个不同的序列号后启动。";
        }
        catch (Exception error) { Status = "装载失败    " + error.Message; }
    }

    [Command] private void NextBatch()
    {
        if (!Loaded || Running || !Finished) return;
        SerialA = SerialB = SerialC = SerialD = "";
        StateA = StateB = StateC = StateD = "等待";
        Finished = CanReport = false;
        Status = "请录入下一批四个不同的序列号。";
        Details = "";
    }

    [Command] public void Start()
    {
        if (_package is not { } package || Running || Finished) return;
        StationInput[] inputs = [new("A", SerialA), new("B", SerialB), new("C", SerialC), new("D", SerialD)];
        try { RunData.Validate(inputs); }
        catch (ArgumentException e) { Status = e.Message; return; }
        Running = true;
        CanReport = false;
        StateA = StateB = StateC = StateD = "运行中";
        Status = "正在执行四工位仿真…";
        Details = "";
        _stop = new();
        var token = _stop.Token;
        Pending = Task.Run(async () =>
        {
            try
            {
                var batch = await package.RunAsync(storage, inputs, token, result =>
                    dispatcher.TryPost(() => Display(result)));
                var text = string.Join("\n\n", batch.Results.Select(r => string.Join("\n", ScriptBench.Describe(r))));
                dispatcher.TryPost(() =>
                {
                    _reports = Path.Combine(batch.Directory, "reports");
                    CanReport = Directory.Exists(_reports);
                    Details = text;
                    bool review = batch.Results.Any(r => r.State != TestRunState.Completed || !r.EvidenceComplete ||
                        r.Verdict is not (TestVerdict.Pass or TestVerdict.Fail));
                    Status = review ? "存在异常或未完成的记录，请复核。" :
                        $"测试结束    合格 {batch.Results.Count(r => r.Verdict == TestVerdict.Pass)}    超限 {batch.Results.Count(r => r.Verdict == TestVerdict.Fail)}";
                    Finished = true;
                });
            }
            catch (Exception e)
            {
                dispatcher.TryPost(() =>
                {
                    Finished = true;
                    Status = token.IsCancellationRequested ? "已取消" : "执行异常    " + e.Message;
                    if (StateA == "运行中") StateA = "未完成";
                    if (StateB == "运行中") StateB = "未完成";
                    if (StateC == "运行中") StateC = "未完成";
                    if (StateD == "运行中") StateD = "未完成";
                });
            }
            finally { dispatcher.TryPost(() => { Running = false; _stop?.Dispose(); _stop = null; }); }
        });
    }

    private void Display(TestRunResult r)
    {
        string state = r.State != TestRunState.Completed ? r.State.ToString() : !r.EvidenceComplete ? "待复核" :
            r.Verdict switch { TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", _ => "待复核" };
        state += $"   {r.Steps.Count} 步";
        switch (r.StationId)
        {
            case "A": StateA = state; break;
            case "B": StateB = state; break;
            case "C": StateC = state; break;
            case "D": StateD = state; break;
        }
    }

    [Command] public void Stop()
    {
        if (_stop == null) return;
        Status = "正在取消，等待工位退出…";
        _stop.Cancel();
    }

    [Command] private void Reports()
    {
        if (!CanReport || _reports == null) return;
        try { Process.Start(new ProcessStartInfo(_reports) { UseShellExecute = true }); }
        catch (Exception e) { Status = e.Message; }
    }
}
