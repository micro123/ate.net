using System.Text;
using System.Text.Json;
using SimpleSharp.TestEngine;

namespace Ate.Simulation;

internal sealed record BenchSettings(int Version, string Device, string Station, string Driver, string Transport,
    int Port, int Baud, string Terminator, int TimeoutMs, double Voltage, double Tolerance, string Source)
{
    internal static BenchSettings Default() => new(1, "supply", "A", "JavaScript", "tcp", 0, 115200, "lf", 2000,
        5, 0.02, BuiltInDriver.Read("source"));

    internal void Validate()
    {
        if (Version != 1 || Device is not { Length: > 0 and <= 48 } ||
            Device.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '-')))
            throw new InvalidDataException("设备名限 1 至 48 个英文字母、数字、点、下划线或短横线。");
        if (Station is not ("A" or "B") || Driver is not ("C#" or "JavaScript") ||
            Transport is not ("tcp" or "uart") || Terminator is not ("lf" or "crlf"))
            throw new InvalidDataException("未知的工位、驱动、传输方式或行结束符。");
        if (Port != 0 && Port is < 1024 or > 65535) throw new InvalidDataException("回环端口请填 0 或 1024 至 65535。");
        if (Baud is < 1 or > 4000000 || TimeoutMs is < 100 or > 8000)
            throw new InvalidDataException("波特率范围为 1 至 4000000，通信超时为 100 至 8000 ms。");
        if (!double.IsFinite(Voltage) || Voltage is < 0 or > 30 || !double.IsFinite(Tolerance) || Tolerance is < 0 or > 30)
            throw new InvalidDataException("模拟电源设定值和容差均应在 0 至 30 V 之间。");
        if (Source == null || Encoding.UTF8.GetByteCount(Source) > 65536 || Driver == "JavaScript" && string.IsNullOrWhiteSpace(Source))
            throw new InvalidDataException("JavaScript 驱动需要非空脚本，最多 64 KiB。");
    }

    internal byte[] Save()
    {
        Validate();
        return JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions { WriteIndented = true });
    }
    internal static BenchSettings Open(byte[] bytes)
    {
        if (bytes.Length > 512 * 1024) throw new InvalidDataException("设备配置文件过大。");
        var settings = JsonSerializer.Deserialize<BenchSettings>(bytes, RunPackage.Strict) ?? throw new InvalidDataException("无效的设备配置。");
        settings.Validate();
        return settings;
    }

    internal TestPlanDefinition Plan() => new()
    {
        Id = "source-test", Main = new()
        {
            Id = "check", TypeId = "power.source.check",
            Arguments = new Dictionary<string, TestBinding>
            {
                ["voltage"] = new(TestBindingSource.Literal, TestValue.Numeric(Voltage, "V")),
                ["tolerance"] = new(TestBindingSource.Literal, TestValue.Numeric(Tolerance, "V"))
            }
        }
    };

    internal async Task<BenchReport> RunAsync(string storage, bool connectOnly, CancellationToken token)
    {
        Validate();
        Extensions.DeviceExtensionStore.Local.Read().CheckModules(SimulationRuntime.Driver(SimulationRuntime.Source, Driver));
        token.ThrowIfCancellationRequested();
        await using var bench = new DeviceBench(storage, Driver == "JavaScript", Transport == "tcp",
            TimeoutMs, Baud, Terminator, Port, Source, Device);
        var plan = bench.Registry.Compile(Plan());
        await bench.ConnectAsync(token);
        if (connectOnly) return new(true, "连接验证通过，模拟电源身份已匹配，输出已确认关闭。", "已核验驱动导出方法和通信绑定。");
        var ticket = bench.Host.Submit(Station, "simulated", plan, cancellationToken: token);
        var result = await ticket.Completion;
        var report = await bench.ArchiveAsync(result, Path.Combine(storage, "reports"));
        var html = TestReports.VerifyDelivery(report) ? Path.Combine(report.Directory!, "report.html") : null;
        string? key = bench.Host.Devices.Snapshot().Single(d => d.Id == Device).ResourceKey;
        bool isolated = bench.Host.Resources.Snapshot().Single(r => r.Key == key).Quarantined;
        var trace = bench.Trace.ToArray();
        var lines = trace.GroupBy(t => t.OperationId).Select(group =>
        {
            var receipt = result.Operations?.FirstOrDefault(o => o.OperationId == group.Key);
            string action = receipt?.Operation switch
            {
                "setVoltage" => "设定电压", "enableOutput" => "开启输出", "disableOutput" => "关闭输出",
                "readback" => "回读状态", _ => "设备操作"
            };
            string calls = string.Join("      ", group.Select(t => t.Method + "  " + (t.Outcome switch
                { "Sent" => "已发送", "Response" => "已应答", _ => "状态未知" })));
            return $"{action}       {calls}";
        });
        string log = string.Join("\n", lines);
        if (isolated || result.State != TestRunState.Completed || !result.EvidenceComplete || bench.Instrument.Enabled)
        {
            var message = isolated ? "设备已隔离，请检查通信与关断记录。" : "测试未完成。";
            return new(false, message, new string(string.Join("\n", result.Errors.Take(2)).Take(512).ToArray()) + "\n" + log, html);
        }
        if (html == null) return new(false, "报告交付未通过校验。", log);
        var voltage = result.Outputs["reading"].Fields["voltage"].Number;
        bool pass = result.Verdict == TestVerdict.Pass;
        return new(pass, $"{(pass ? "通过" : "超出容差")}    回读 {voltage:0.####} V    误差 {Math.Abs(Voltage - voltage):0.####} V    输出已关闭", log, html);
    }
}

internal sealed record BenchReport(bool Passed, string Summary, string Log, string? Html = null);
