using Ate.Components;
using Ate.Outputs;
using SimpleSharp.TestEngine;

using SimpleSharp.SignalProcessing;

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
        if (input.Unit != "V" || !double.IsInteger(orders) || orders is < 2 or > 32)
            throw new InvalidDataException("需要电压记录和 2 至 32 阶谐波");
        HarmonicResult spectrum;
        try
        {
            spectrum = HarmonicSpectrum.Project(input.Samples, 1000 / input.PeriodMs, fundamental, (int)orders,
                PhaseReference.Sine, minimumFundamentalRms: 1e-12, token: token);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("需要有效基波、整周期电压记录且最高分析频率低于采样率的一半", error);
        }
        var bins = spectrum.Bins.Select(bin => TestValue.Record(new Dictionary<string,TestValue>
        {
            ["frequency"] = TestValue.Numeric(bin.FrequencyHz, "Hz"),
            ["rms"] = TestValue.Numeric(bin.Rms, "V"),
            ["phase"] = bin.PhaseDegrees is { } phase ? TestValue.Numeric(phase, "deg") : TestValue.Null
        })).ToList();
        return new(new Dictionary<string,TestValue>
        {
            ["bins"] = TestValue.List(bins), ["ratio"] = TestValue.Numeric(spectrum.ThdPercent, "%")
        }, Diagnostics: [$"整周期投影 · {spectrum.SampleCount} 点 · {spectrum.FundamentalCycles} 周期 · 相位参考为首样本正弦"]);
    }
}
