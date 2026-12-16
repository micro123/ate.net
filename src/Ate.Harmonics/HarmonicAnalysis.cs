using Ate.Components;
using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate.Harmonics;

public sealed class HarmonicAnalysis : IAteExtension
{
    internal static OutputType Number(string unit) => OutputType.Basic(OutputKind.Number,unit);
    internal static ExtensionAlgorithm Spectrum => new("spectrum",1,
        [new("input",OutputType.Channel("V")),new("frequency",Number("Hz")),new("orders",Number("count"))],
        [new("bins",new HarmonicTable().Type,HarmonicTable.Native),new("ratio",Number("%"))]);

    public ExtensionDeclaration Declaration => new("ate.harmonics",1,[Spectrum]);

    public TestStepRegistration Register(ExtensionAlgorithm algorithm,IExtensionInputs inputs) =>
        Spectrum.Register(() => new AnalysisStep(inputs));

    public IExtensionType Converter(string typeIdentity) => typeIdentity == new HarmonicTable().Type.Identity
        ? new HarmonicTable() : throw new InvalidDataException("未登记的频谱类型");

    private sealed class AnalysisStep(IExtensionInputs inputs) : ITestStep
    {
        private int _used;
        public Task<TestStepOutput> ExecuteAsync(TestStepContext context,CancellationToken token)
        {
            if (Interlocked.Exchange(ref _used,1) != 0) throw new InvalidOperationException("分析实例正在使用或已经结束");
            double frequency = context.Inputs["frequency"].Number;
            double orders = context.Inputs["orders"].Number;
            return Task.FromResult(Evaluate(inputs.Signal("input"),frequency,orders,token));
        }
    }

    // Coherent sampling only, with phase relative to a sine at sample 0.
    public static TestStepOutput Evaluate(ExtensionSignal input,double fundamental,double orders,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var samples = input.Samples;
        double cycles = samples.Count * input.PeriodMs / 1000 * fundamental;
        if (input.Unit != "V" || !double.IsInteger(orders) || orders is <2 or >32 ||
            !double.IsFinite(cycles) || input.PeriodMs <= 0 || fundamental <= 0 || cycles < .999999999 ||
            Math.Abs(cycles-Math.Round(cycles)) > 1e-8 || 2 * orders * cycles >= samples.Count)
            throw new InvalidDataException("需要整周期电压记录、2 至 32 阶且最高分析频率低于采样率的一半");
        var bins = new List<TestValue>();
        double first = 0, sum = 0;
        for (int order=1; order<=orders; order++)
        {
            double omega = Math.Tau*order*Math.Round(cycles)/samples.Count;
            double x = 0, y = 0;
            for (int i=0; i<samples.Count; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                var (sin,cos) = Math.SinCos(omega*i);
                x += samples[i]*sin;
                y += samples[i]*cos;
            }
            double rms = double.Hypot(x,y) * Math.Sqrt(2) / samples.Count;
            double angle = Math.Atan2(y,x) * (180/Math.PI);
            if (order == 1)
            {
                if (rms <= 1e-12 || !double.IsFinite(rms)) throw new InvalidDataException("基波有效值无效，无法求失真率");
                first = rms;
            }
            else sum += (rms/first)*(rms/first);
            bins.Add(TestValue.Record(new Dictionary<string,TestValue>
            {
                ["frequency"]=TestValue.Numeric(order*fundamental,"Hz"),
                ["rms"]=TestValue.Numeric(rms,"V"),
                ["phase"]=rms > first*1e-12 ? TestValue.Numeric(angle,"deg") : TestValue.Null
            }));
        }
        token.ThrowIfCancellationRequested();
        return new(new Dictionary<string,TestValue>
        {
            ["bins"]=TestValue.List(bins),["ratio"]=TestValue.Numeric(100*Math.Sqrt(sum),"%")
        },Diagnostics:[$"整周期投影 · {samples.Count} 点 · {Math.Round(cycles):G} 周期 · 相位参考为首样本正弦"]);
    }
}
