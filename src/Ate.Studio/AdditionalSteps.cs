using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;
using SimpleSharp.TestEngine.ScpiSimulation;

namespace Ate;

public enum CaptureAction { Wait, Read, Check }
public enum SampleWindow { Entire, FirstHalf, LastHalf }

public static class AdditionalSteps
{
    public static string Label(CaptureAction item) => item switch
    {
        CaptureAction.Wait => "稳定等待 100 ms",
        CaptureAction.Read => "读取电压",
        CaptureAction.Check => "仪表自检",
        _ => throw new InvalidDataException("未知测试项。")
    };

    public static void Register(TestRegistry registry)
    {
        registry.RegisterUnit("mA");
        registry.RegisterUnit("mW");
        registry.Register(SimulatedLoad.Registration());
        foreach (var metric in Metric.All) registry.Register(metric.Registration());
        registry.Register(new TestStepRegistration("ate.wait", 1, [], [], () => new DelayStep()));
        registry.Register(new TestStepRegistration("ate.check", 1, [], [new("passed", TestValueKind.Boolean)],
            () => new CheckStep(), RequiredDeviceCapabilities: new Dictionary<string, string> { ["meter"] = "selftest" }));
    }

    private sealed class DelayStep : ITestStep
    {
        public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken cancellationToken)
        {
            await Task.Delay(100, cancellationToken);
            return TestStepOutput.Empty;
        }
    }

    private sealed class CheckStep : ITestStep
    {
        public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken cancellationToken)
        {
            var result = await context.DeviceAsync("meter", ScpiSimulationWorkspace.SelfTest.Name,
                cancellationToken: cancellationToken);
            if (!result["passed"].Boolean) throw new TestStepException("MeterSelfTest", "仿真仪表自检未通过。");
            return new(new Dictionary<string, TestValue> { ["passed"] = result["passed"] });
        }
    }

    public static TestStepDefinition Make(CaptureAction action, int position, string previous) => new()
    {
        Id = $"item-{position}", Version = 1, Title = Label(action), DependsOn = [previous],
        TypeId = action switch
        {
            CaptureAction.Wait => "ate.wait",
            CaptureAction.Read => "scpi.measure",
            CaptureAction.Check => "ate.check",
            _ => throw new InvalidDataException("未知测试项。")
        }
    };

    public static string WindowLabel(SampleWindow window) => window switch
    {
        SampleWindow.Entire => "全段 256 点",
        SampleWindow.FirstHalf => "前 128 点",
        SampleWindow.LastHalf => "后 128 点",
        _ => throw new InvalidDataException("未知统计范围。")
    };
}
