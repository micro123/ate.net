using System.Buffers.Binary;
using Ate.Devices;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed record MeasurementResult(string Id, string Unit, double Value, double Low, double High, TestVerdict Verdict);
public sealed record VerdictRow(TestVerdict Verdict, string Label, string Reading, string Rule)
{
    public string Status => Verdict switch { TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", TestVerdict.NotEvaluated => "仅记录", _ => "待复核" };
}

public sealed record StationInput(string Id, string Serial);
public sealed record Trace(Guid Source, double[] Samples, double Period, string Unit = "V",
    string Channel = "", string? Clock = null, int FirstSample = 0, Guid Run = default, string Label = "");
public sealed record BatchResult(Guid Id, string Directory, IReadOnlyList<TestRunResult> Results,
    IReadOnlyDictionary<string, Trace> Traces)
{
    public bool TemplateFailed { get; init; }
    internal DataFiles.PlannedStep[] Positions { get; init; } = [];
    public DataFiles.SaveStatus? DataFile { get; init; }
}

internal static class RunData
{
    internal static bool LocalMeasurement(TestRunResult run) => run.PlanId == Visual.VisualRun.PlanId &&
        !run.Simulation && run.Inputs.GetValueOrDefault("localInstruments")?.Boolean == true &&
        run.Purpose is TestRunPurpose.LiveDebug or TestRunPurpose.Diagnostic;

    internal static void Validate(IReadOnlyList<StationInput> inputs, bool single = false)
    {
        if (!inputs.Select(input => input.Id).SequenceEqual(single ? ["A"] : new[] { "A", "B", "C", "D" }))
            throw new ArgumentException("请检查工位。");
        ValidateSerials(inputs, "");
    }

    internal static void ValidateSerials(IReadOnlyList<StationInput> inputs, string prefix)
    {
        if (inputs.Any(input => string.IsNullOrWhiteSpace(input.Serial) || input.Serial.Length > 48 ||
                input.Serial != input.Serial.Trim() || input.Serial.Any(char.IsControl)) ||
            inputs.Select(input => input.Serial).Distinct(StringComparer.OrdinalIgnoreCase).Count() != inputs.Count)
            throw new ArgumentException("请检查工位及序列号。");
        if (prefix != "" && inputs.Any(s => !s.Serial.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("每件序列号必须以 " + prefix + " 开头。");
    }

    // Only while completing this station. Never regenerate a delivery from an archive read.
    // The engine persists a fixed result even for a ticket cancelled before execution.
    internal static async Task<TestRunResult> FinishReportAsync(TestDataStore data, TestRunResult result, string destination)
    {
        if (!result.Simulation || result.EvidenceComplete || result.RequiredReport == null ||
            Directory.Exists(destination) || File.Exists(destination)) return result;
        var service = new TestReportService(data);
        var id = result.StationRunId;
        try
        {
            var jobs = service.Jobs(id);
            bool queued = result.State == TestRunState.Cancelled && result.Steps.Count == 0 && jobs.Count == 0;
            if (!queued && jobs is not [{ State: "Failed" }]) return result;

            // The measurement has already stopped. Its cancellation token must not abort the receipt.
            if (!queued) await Task.Delay(50).ConfigureAwait(false);
            if (Directory.Exists(destination) || File.Exists(destination)) return result;
            var retry = await service.RetryRequiredAsync(id, destination).ConfigureAwait(false);
            var saved = TestHistory.Open(data, id);
            if (saved.State != result.State || saved.Verdict != result.Verdict || saved.StationRunId != id)
                throw new InvalidDataException("复核结果与原运行不一致。");
            if (saved.EvidenceComplete && !TestReports.VerifyDelivery(retry))
                throw new InvalidDataException("报告回执与交付文件不一致。");
            return result with { EvidenceComplete = saved.EvidenceComplete, Errors = saved.Errors };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            return result with { EvidenceComplete = false, Errors = Array.AsReadOnly(
                result.Errors.Append("报告补交未确认，保留原测量结果。 " + error.Message).ToArray()) };
        }
    }

    private const string ConfiguredWave = "VisualFloat64LE/v2";
    private const string InstrumentWave = "InstrumentFloat64LE/v1";
    private const int ChunkSamples = 4096;
    private const string VisualWave = "VisualFloat64LE/v1", ScriptWave = "ScriptFloat64LE/v1";

    internal static async Task<TestValue> WriteWaveAsync(TestStepContext context, double[] samples, double period,
        string channel, string unit, CancellationToken token, TestArtifactDeviceSource? device = null,
        string? clock = null, int firstSample = 0, Visual.WaveSampling? sampling = null, DeviceSampling? instrument = null)
    {
        token.ThrowIfCancellationRequested();
        sampling?.Validate();
        if (instrument != null && (device == null || clock != null || firstSample != 0 || sampling != null ||
            samples.Length != instrument.Count || instrument.Channel != channel || instrument.PeriodSeconds != period))
            throw new InvalidDataException("设备波形与本次采样设置不符。");
        if (samples.Length < 2 || !double.IsFinite(period) || period <= 0 ||
            (sampling == null ? samples.Length > (instrument?.Native == true ? DeviceSampling.MaxNative : 1024) :
                device != null || clock != null || firstSample != 0 || sampling.Count != samples.Length ||
                unit != "V" || sampling.PeriodMs / 1000 != period))
            throw new InvalidDataException("波形格式无效。");
        var bytes = new byte[Math.Min(samples.Length,ChunkSamples) * sizeof(double)];
        var metadata = new Dictionary<string, TestValue>
        {
            ["channel"] = TestValue.String(channel), ["unit"] = TestValue.String(unit),
            ["samplePeriod"] = TestValue.Numeric(period, "s"), ["sampleCount"] = TestValue.Numeric(samples.Length, "count")
        };
        if (clock != null)
        {
            metadata["clock"] = TestValue.String(clock);
            metadata["firstSample"] = TestValue.Numeric(firstSample, "count");
        }
        if (instrument != null) metadata["coupling"] = TestValue.String(instrument.Coupling);
        string name = instrument != null ? "instrument-wave" : device == null ? "visual-wave" : "script-wave";
        await using var writer = context.Data.Begin(TestDataKind.RawDevice, name, "application/x-float64-le",
            samples.Length * sizeof(double), true, source: instrument != null ? InstrumentWave : sampling != null ? ConfiguredWave :
                device == null ? VisualWave : ScriptWave, metadata: metadata, deviceSource: device);
        for (int offset = 0; offset < samples.Length; offset += ChunkSamples)
        {
            token.ThrowIfCancellationRequested();
            int length = Math.Min(samples.Length - offset,ChunkSamples);
            for (int i = 0; i < length; i++)
            {
                double sample = samples[offset+i];
                if (!double.IsFinite(sample)) throw new InvalidDataException("波形采样值无效");
                BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * sizeof(double)),sample);
            }
            await writer.WriteAsync(bytes.AsMemory(0,length * sizeof(double)), token);
        }
        var receipt = await writer.CommitAsync(cancellationToken: token);
        context.Data.Attach(receipt.ArtifactId);
        return TestValue.Artifact(receipt.ArtifactId.ToString());
    }

    internal static Trace? ReadTrace(TestDataStore data, TestRunResult result) => ReadTraces(data, result).FirstOrDefault();

    internal static IEnumerable<Trace> ReadTraces(TestDataStore data, TestRunResult result, Visual.VisualProject? snapshot = null)
    {
        string format = result.PlanId switch
        {
            Visual.VisualRun.PlanId => VisualWave, "script-bench" => ScriptWave, _ => "ScpiFloat64LE/v1"
        };
        foreach (var step in result.Steps)
        {
            var raw = step.Outputs.GetValueOrDefault(format is VisualWave or ScriptWave ? "wave" : "raw");
            var block = format == VisualWave && step.Outputs.TryGetValue("node", out var key)
                ? snapshot?.Blocks.SingleOrDefault(b => b.Id == key.Text) : null;
            if (block is { Kind:Visual.BlockKind.Device, Wave:true })
            {
                var role = snapshot!.DeviceRoles!.Single(r => r.Id == block.Device);
                var primitive = role.Driver.Domain.Resolve(block.Action);
                if (!Guid.TryParse(raw?.Text, out var id) || raw.Kind != TestValueKind.Artifact ||
                    !block.Settings!.Equals(step.Outputs.GetValueOrDefault("deviceArguments")) ||
                    step.Outputs.GetValueOrDefault("driverDigest")?.Text != role.Driver.Digest ||
                    step.Outputs.GetValueOrDefault("method")?.Text != primitive.Method.Name)
                    throw new InvalidDataException("设备采样附件、驱动或输入参数不符。");
                yield return ReadCapture(data, result, step, InstrumentWave, id, null, block, primitive.Acquisition!(block.Settings));
                continue;
            }
            if (raw?.Kind != TestValueKind.Artifact) continue;
            yield return ReadCapture(data,result,step,block?.Sampling == null ? format : ConfiguredWave,Guid.Parse(raw.Text!),block?.Sampling);
        }
    }

    private static Trace ReadCapture(TestDataStore data, TestRunResult result, TestStepResult step, string format, Guid source,
        Visual.WaveSampling? sampling, Visual.Block? device = null, DeviceSampling? instrument = null)
    {
        using var reader = data.OpenArtifact(source);
        var descriptor = reader.Artifact.Descriptor;
        var meta = descriptor.Metadata;
        if (descriptor.StationRunId != result.StationRunId || descriptor.Kind != TestDataKind.RawDevice ||
            descriptor.Source != format || meta is null || meta["samplePeriod"].Unit != "s" || meta["samplePeriod"].Number <= 0 ||
            reader.Stream.Length != meta["sampleCount"].Number * sizeof(double))
            throw new InvalidDataException("波形来源或格式与测试程序不一致。");
        double count = meta["sampleCount"].Number;
        bool valid = format switch
        {
            InstrumentWave => instrument != null && device != null && (instrument.Native
                    ? count is >= 2 and <= DeviceSampling.MaxNative && double.IsFinite(meta["samplePeriod"].Number)
                    : count == instrument.Count && meta["samplePeriod"].Number == instrument.PeriodSeconds) &&
                meta["unit"].Text == device.Unit &&
                meta["channel"].Text == instrument.Channel && meta.GetValueOrDefault("coupling")?.Text == instrument.Coupling &&
                descriptor.Required && descriptor.Invocation?.InvocationId == step.Invocation.InvocationId &&
                descriptor.DeviceSource is { } origin && origin.Role == device.Device &&
                step.Outputs.GetValueOrDefault("identity")?.Text == origin.PhysicalId &&
                result.Operations?.Count(o => o.Invocation.InvocationId == step.Invocation.InvocationId &&
                    o.Binding == origin && o.Operation == device.Action!.Method && o.CallbackReturned && o.ErrorCode == null) == 1,
            VisualWave => count == 64 && meta["samplePeriod"].Number == 1d / 64 && meta["unit"].Text == "V" &&
                descriptor.Invocation?.InvocationId == step.Invocation.InvocationId &&
                meta["channel"].Text == step.Outputs["node"].Text,
            ConfiguredWave => sampling != null && count == sampling.Count &&
                meta["samplePeriod"].Number == sampling.PeriodMs / 1000 && meta["unit"].Text == "V" &&
                descriptor.Invocation?.InvocationId == step.Invocation.InvocationId && !meta.ContainsKey("clock") &&
                meta["channel"].Text == step.Outputs["node"].Text,
            ScriptWave => count is >= 2 and <= 1024,
            _ => count == 256 && meta["unit"].Text == "V"
        };
        if (!valid) throw new InvalidDataException("波形元数据与步骤不符。");
        string label = step.Outputs.GetValueOrDefault(format is VisualWave or ConfiguredWave or InstrumentWave ? "title" : "label")?.Text ?? "";
        string? clock = meta.GetValueOrDefault("clock")?.Text;
        double first = meta.GetValueOrDefault("firstSample")?.Number ?? 0;
        if (!double.IsFinite(meta["samplePeriod"].Number) || !double.IsInteger(meta["sampleCount"].Number) ||
            string.IsNullOrWhiteSpace(meta["unit"].Text) || !double.IsInteger(first) || first is < 0 or > int.MaxValue ||
            clock != null && (!Scripts.LabPlan.Name(clock) || !meta.ContainsKey("firstSample")) ||
            clock == null && meta.ContainsKey("firstSample"))
            throw new InvalidDataException("波形采样元数据不完整。");
        var values = new double[(int)meta["sampleCount"].Number];
        var buffer = new byte[Math.Min(values.Length,ChunkSamples) * sizeof(double)];
        for (int offset = 0; offset < values.Length; offset += ChunkSamples)
        {
            int length = Math.Min(values.Length-offset,ChunkSamples);
            reader.Stream.ReadExactly(buffer.AsSpan(0,length * sizeof(double)));
            for (int i = 0; i < length; i++)
            {
                double sample = BinaryPrimitives.ReadDoubleLittleEndian(buffer.AsSpan(i * sizeof(double)));
                if (!double.IsFinite(sample)) throw new InvalidDataException("采样值无效。");
                values[offset+i] = sample;
            }
        }
        return new(source, values, meta["samplePeriod"].Number, meta["unit"].Text!,
            meta.GetValueOrDefault("channel")?.Text ?? "", clock, (int)first, result.StationRunId, label);
    }
}
