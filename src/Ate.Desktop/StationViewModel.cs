using SimpleSharp.Gui;
using SimpleSharp.Gui.Mvvm;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class StationViewModel : ObservableObject
{
    private readonly ConsoleViewModel _owner;
    public string Id { get; }
    [Observable] private string _meter = "";
    public void SelectMeter(bool script) => Meter = script ? "JS · " + Id : Id is "A" or "B" ? "M01  共享" : Id == "C" ? "M02" : "M03";

    [Observable]
    [NotifyPropertyChangedFor(nameof(SerialLabel))]
    private string _serial;
    public string SerialLabel => Serial.Length <= 16 ? Serial : $"{Serial[..6]}…{Serial[^7..]}";
    [Observable] private string _reading = "—";
    [Observable] private string _elapsed = "—";
    [Observable] private string _status = "就绪";
    [Observable] private Color _ink = Color.FromRgb(0x455E73);
    [Observable] private bool _editable = true;

    public StationViewModel(ConsoleViewModel owner, string id)
    {
        Id = id;
        SelectMeter(false);
        _owner = owner;
        _serial = "SIM-000" + id;
    }

    [Command] private void Edit() => _owner.Edit(this);

    public void Reset(bool running)
    {
        Editable = !running;
        Reading = Elapsed = "—";
        Status = running ? "执行中" : "就绪";
        Ink = Color.FromRgb(running ? 0x075FCBu : 0x455E73u);
    }

    public void Show(TestRunResult result)
    {
        if (result.PlanId == "script-bench")
            Reading = $"{result.Steps.Count(s => s.Verdict == TestVerdict.Pass)} / {result.Steps.Count}";
        else if (result.Outputs.TryGetValue("rms", out var value) && value.Kind == TestValueKind.Number && value.Unit == "V")
            Reading = $"{value.Number:F4}";
        Elapsed = $"{(result.FinishedAt - result.StartedAt).TotalSeconds:F2} s";
        (Status, uint color) = result switch
        {
            { State: TestRunState.Cancelled } => ("已取消", 0x526576u),
            { State: not TestRunState.Completed } => ("异常", 0x995000u),
            { EvidenceComplete: false } => ("待复核", 0x995000u),
            { Verdict: TestVerdict.Pass } => ("合格", 0x00715Bu),
            { Verdict: TestVerdict.Fail } => ("超限", 0xBD2D3Cu),
            _ => ("待复核", 0x995000u)
        };
        Ink = Color.FromRgb(color);
    }
}
