using System.Globalization;
using Ate.Scripts;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class InstrumentViewModel : ObservableObject
{
    private readonly ConsoleViewModel _owner;
    public string Role { get; }
    [Observable] private string _address = "";
    [Observable] private string _state = "未连接";
    [Observable] private string _operation = "read";
    [Observable] private string _parameter = "0";
    [Observable] private string _reading = "—";
    [Observable] private string _description = "";
    [Observable] private bool _canRead;
    [Observable] private bool _canReset;
    [Observable] private bool _hasSamples;
    [Observable] private ChartData _samples = new([]);
    internal event Action? Fit;

    internal InstrumentViewModel(ConsoleViewModel owner, Route route, LabPlan plan)
    {
        _owner = owner;
        Role = route.Role;
        var item = plan.Library.FirstOrDefault(i => i.Role == Role);
        if (item == null) return;
        Operation = item.Command;
        Parameter = (plan.Sequence.FirstOrDefault(s => s.Item == item.Name)?.Argument ?? item.Min)
            .ToString("G", CultureInfo.InvariantCulture);
    }

    [Command] private void Measure() => _owner.ManualOperation("read", this);
    [Command] private void Disconnect() => _owner.ManualOperation("fault", this);
    [Command] private void Reset() => _owner.ManualOperation("reset");
    [Command] private void Manager() => _owner.OpenManager();

    internal void Clear(string reason)
    {
        Reading = "—";
        HasSamples = false;
        Samples = new([]);
        Description = reason;
    }

    internal void Result(WorkerReply data, string unit)
    {
        Reading = $"{data.Value:G9} {unit}";
        Description = $"{Operation}    参数 {Parameter}";
        HasSamples = data.Samples != null;
        if (data.Samples is { } values)
        {
            Description += $"    /    {values.Length} 点    Δt {data.Period * 1e6:G6} µs";
            Samples = new([new ChartSeries("manual", Role, new SampledData(values, step: data.Period * 1000), unit)],
                "ms", new(new(Guid.NewGuid(), 1), 1));
            Fit?.Invoke();
        }
        else Samples = new([]);
    }
}
