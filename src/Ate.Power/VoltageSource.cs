using SimpleSharp.TestEngine;

namespace Ate.Power;

/// <summary>直流电压源接口。物理范围、保护及安全核验由具体驱动负责。</summary>
public static class VoltageSource
{
    public const string SetVoltage = "setVoltage";
    public const string EnableOutput = "enableOutput";
    public const string DisableOutput = "disableOutput";
    public const string Readback = "readback";

    public static readonly TestDomainType Reading = new(new("power.dc.reading", 1),
        new("reading", TestValueKind.Record, Members: Array.AsReadOnly<TestParameter>([
            new("voltage", TestValueKind.Number, Unit: "V"), new("enabled", TestValueKind.Boolean)
        ])));
    public static readonly TestDeviceInterface Contract = new(new("power.dc.voltage-source", 1),
        Array.AsReadOnly<TestDeviceMethod>([
            new(SetVoltage, Array.AsReadOnly<TestParameter>([new("voltage", TestValueKind.Number, Unit: "V")]), []),
            new(EnableOutput, [], []),
            new(DisableOutput, [], []),
            new(Readback, [], Array.AsReadOnly([Reading.Port("reading")]))
        ]));
}

/// <summary>示例测试原语只使用 source 角色，不依赖具体品牌、传输协议或脚本宿主。</summary>
public sealed class PowerExtension : ITestEngineExtension
{
    public TestExtensionId Identity { get; } = new("ate.power", 1);
    public void Register(TestExtensionBuilder builder)
    {
        builder.RegisterDomainType(VoltageSource.Reading);
        builder.RegisterDeviceInterface(VoltageSource.Contract);
        builder.RegisterStep(new("power.source.check", 1,
            [new("voltage", TestValueKind.Number, Unit: "V"), new("tolerance", TestValueKind.Number, Unit: "V", Minimum: 0)],
            [VoltageSource.Reading.Port("reading")], () => new CheckSource())
        {
            RequiredDeviceInterfaces = new Dictionary<string, TestContractId> { ["source"] = VoltageSource.Contract.Identity }
        });
    }

    private sealed class CheckSource : ITestStep
    {
        public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
        {
            await context.RegisterCleanupAsync("source-off", async (cleanup, cleanupToken) =>
            {
                await cleanup.DeviceAsync("source", VoltageSource.DisableOutput, cancellationToken: cleanupToken);
                var state = await cleanup.DeviceAsync("source", VoltageSource.Readback, cancellationToken: cleanupToken);
                if (state["reading"].Fields["enabled"].Boolean)
                    throw new TestStepException("OutputStillEnabled", "电压源未确认关闭输出。", stateKnown: false);
            }, maximumDeviceOperations: 2);
            var setting = context.Inputs["voltage"];
            await context.DeviceAsync("source", VoltageSource.SetVoltage,
                new Dictionary<string, TestValue> { ["voltage"] = setting }, token);
            await context.DeviceAsync("source", VoltageSource.EnableOutput, cancellationToken: token);
            var values = await context.DeviceAsync("source", VoltageSource.Readback, cancellationToken: token);
            var reading = values["reading"].Fields;
            var pass = reading["enabled"].Boolean &&
                Math.Abs(reading["voltage"].Number - setting.Number) <= context.Inputs["tolerance"].Number;
            return new(values, pass ? TestVerdict.Pass : TestVerdict.Fail);
        }
    }
}
