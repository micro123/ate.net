using System.Buffers.Binary;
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
}

internal static class RunData
{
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
    private const int ChunkSamples = 4096;
    private const string VisualWave = "VisualFloat64LE/v1", ScriptWave = "ScriptFloat64LE/v1";

    internal static async Task<TestValue> WriteWaveAsync(TestStepContext context, double[] samples, double period,
        string channel, string unit, CancellationToken token, TestArtifactDeviceSource? device = null,
        string? clock = null, int firstSample = 0, Visual.WaveSampling? sampling = null)
    {
        token.ThrowIfCancellationRequested();
        sampling?.Validate();
        if (samples.Length < 2 || !double.IsFinite(period) || period <= 0 ||
            (sampling == null ? samples.Length > 1024 :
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
        await using var writer = context.Data.Begin(TestDataKind.RawDevice, device == null ? "visual-wave" : "script-wave", "application/x-float64-le",
            samples.Length * sizeof(double), true, source: sampling != null ? ConfiguredWave :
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
            if (raw?.Kind != TestValueKind.Artifact) continue;
            var sampling = format == VisualWave ? snapshot?.Blocks.SingleOrDefault(b => b.Id == step.Outputs["node"].Text)?.Sampling : null;
            yield return ReadCapture(data,result,step,sampling == null ? format : ConfiguredWave,Guid.Parse(raw.Text!),sampling);
        }
    }

    private static Trace ReadCapture(TestDataStore data, TestRunResult result, TestStepResult step, string format, Guid source, Visual.WaveSampling? sampling)
    {
        using var reader = data.OpenArtifact(source);
        var descriptor = reader.Artifact.Descriptor;
        var meta = descriptor.Metadata;
        if (descriptor.StationRunId != result.StationRunId || descriptor.Kind != TestDataKind.RawDevice ||
            descriptor.Source != format || meta is null || meta["samplePeriod"].Unit != "s" || meta["samplePeriod"].Number <= 0 ||
            reader.Stream.Length != meta["sampleCount"].Number * sizeof(double))
            throw new InvalidDataException("波形来源或格式与仿真程序不一致。");
        double count = meta["sampleCount"].Number;
        bool valid = format switch
        {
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
        string label = step.Outputs.GetValueOrDefault(format is VisualWave or ConfiguredWave ? "title" : "label")?.Text ?? "";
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
