using System.Globalization;
using Ate.Devices;
using Ate.Outputs;
using Ate.Scripts;
using Ate.Visual;

namespace Ate.Simulation;

// This is an ordinary editable program. The desktop hosts do not dispatch on its name.
internal static class SignalExample
{
    private sealed record Output(string Shape, int Hertz, double Vpp);
    private static readonly (string Title, Output? First, Output? Second)[] Tests =
    [
        ("当前波形 · 只读采集", null, null),
        ("第一组 · 正弦与矩形", new("sine",5000,3), new("rectangle",8000,4)),
        ("第二组 · 矩形与正弦", new("rectangle",12000,4), new("sine",16000,2)),
        ("第三组 · 正弦与矩形", new("sine",20000,5), new("rectangle",6000,3))
    ];

    internal static VisualProject Create()
    {
        static DeviceRole Role(string id, DeviceDomain d) => new(id, SimulationRuntime.Driver(d,"C#"), d.DefaultLink);
        var basis = new VisualProject("FY3900_Scope", [])
        {
            FaultStation = "", Model = "AFG",
            Operator = OperatorPlan.Default with { Caption = "双路信号直连", StartLabel = "开始测试" },
            DeviceRoles = [Role("afg", SignalDomains.Generator), Role("scope", SignalDomains.Recorder)]
        };
        var calls = new List<ProgramStep>();
        var items = new List<ItemMethod>();
        for (int i=0; i<Tests.Length; i++)
        {
            var (title, first, second) = Tests[i];
            var body = new List<ProgramStep>();
            if (first != null && second != null)
            {
                var apply = SignalDomains.Generator.Primitives[0];
                var parameters = apply.Form!.Build(f =>
                {
                    var signal = f.Path.EndsWith('1') ? first : second;
                    return f.Parse(f.Path[..^1] switch
                    {
                        "wave" => signal.Shape, "hz" => signal.Hertz.ToString(CultureInfo.InvariantCulture),
                        _ => signal.Vpp.ToString(CultureInfo.InvariantCulture)
                    });
                });
                body.Add(new(apply.Block("apply","afg") with { Settings = parameters }));
                body.Add(new(new("settle", BlockKind.Wait, "等待波形稳定", Value:350)));
            }
            Channel(body, 3, first);
            Channel(body, 4, second);
            var item = new ItemMethod("Test" + i, title, [..body], [], [], [], [], [], []);
            calls.Add(ProgramStep.Call("g" + i, title, item.Id));
            items.Add(item);
        }
        var program = new TestProgram(TestEnvironment.Empty,
            new("AFG1 → CH3    AFG2 → CH4", [], [..calls], [], []), [..items]);
        var project = program.Apply(basis);
        var ports = OutputCatalog.For(project);
        var ops = program.Expand().Operations;
        ViewPage Page(ProgramStep call)
        {
            List<PageView> views = [];
            for (int side=0; side<2; side++)
            {
                string channel = "CH" + (side+3);
                void Add(string id, string label, string output, int x, int y, int w, int h)
                {
                    string instance = ops.Single(p => p.Value.Call == call && p.Value.Step?.Node.Id == id).Key;
                    var port = ports.Single(p => p.Instance == instance && p.Output == output);
                    views.Add(PageView.Create(id, channel + "  " + label, port, ViewSelection.For(port),
                        x, y, output == "wave" ? "trend" : "reading", w, h) with { Precision = port.Type.Unit == "Hz" ? null : 4 });
                }
                Add(channel + "wave", "电压波形", "wave", side*6, 0, 6, 4);
                Add(channel + "freqResult", "频率", "reading", side*6, 4, 3, 2);
                Add(channel + "spanResult", "峰峰值", "reading", side*6+3, 4, 3, 2);
                Add(channel + "rmsResult", "有效值", "reading", side*6, 6, 3, 2);
                Add(channel + "dutyResult", "正占空比", "reading", side*6+3, 6, 3, 2);
            }
            return new(call.Node.Id, call.Node.Title, [..views]);
        }
        return project.WithDisplay(new(calls.Select(Page).ToArray(), []));
    }

    private static void Channel(List<ProgramStep> body, int ch, Output? output)
    {
        var measure = SignalDomains.Recorder.Primitives[0];
        string prefix = "CH" + ch, wave = prefix + "wave";
        body.Add(new(measure.Block(wave, "scope") with
        {
            Title = prefix + " · 读取电压波形", Settings = measure.Form!.Build(f => f.Parse(prefix))
        }));
        void Metric(string id, string name, BlockKind kind, string unit, double nominal, double tolerance)
        {
            string key = prefix + id;
            body.Add(new(new(key, kind, prefix + " " + name, Input:wave, Unit:unit)));
            body.Add(new(output == null
                ? new(key + "Result", BlockKind.Report, "记录 " + prefix + " " + name, Input:key, Unit:unit)
                : new(key + "Result", BlockKind.Check, prefix + " " + name + "判定", Input:key,
                    Unit:unit, Low:Math.Round(nominal-tolerance,4), High:Math.Round(nominal+tolerance,4))));
        }
        double hz = output?.Hertz ?? 0, vpp = output?.Vpp ?? 0;
        bool sine = output?.Shape == "sine";
        double rms = vpp / (sine ? 2*Math.Sqrt(2) : 2);
        Metric("freq","频率",BlockKind.CrossingFrequency,"Hz",hz,hz*.01);
        Metric("span","峰峰值",BlockKind.Span,"V",vpp,vpp*(sine ? .1 : .2));
        Metric("rms","有效值",BlockKind.Rms,"V",rms,rms*.07);
        Metric("duty","正占空比",BlockKind.DutyCycle,"%",50,2);
        Metric("mean","平均值",BlockKind.Mean,"V",0,vpp*.05);
    }
}
