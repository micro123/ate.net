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
    IReadOnlyDictionary<string, Trace> Traces);

internal static class RunData
{
    internal static void Validate(IReadOnlyList<StationInput> inputs, bool single = false)
    {
        if (!inputs.Select(input => input.Id).SequenceEqual(single ? ["A"] : new[] { "A", "B", "C", "D" }) ||
            inputs.Any(input => string.IsNullOrWhiteSpace(input.Serial) || input.Serial.Length > 48 ||
                input.Serial != input.Serial.Trim() || input.Serial.Any(char.IsControl)) ||
            inputs.Select(input => input.Serial).Distinct(StringComparer.OrdinalIgnoreCase).Count() != inputs.Count)
            throw new ArgumentException("请检查工位及序列号。");
    }

    private const string VisualWave = "VisualFloat64LE/v1", ScriptWave = "ScriptFloat64LE/v1";

    internal static async Task<TestValue> WriteWaveAsync(TestStepContext context, double[] samples, double period,
        string channel, string unit, CancellationToken token, TestArtifactDeviceSource? device = null,
        string? clock = null, int firstSample = 0)
    {
        if (samples.Length is < 2 or > 1024 || !double.IsFinite(period) || period <= 0 ||
            samples.Any(s => !double.IsFinite(s))) throw new InvalidDataException("波形格式无效。");
        var bytes = new byte[samples.Length * sizeof(double)];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8), samples[i]);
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
            bytes.Length, true, source: device == null ? VisualWave : ScriptWave, metadata: metadata,
            deviceSource: device);
        await writer.WriteAsync(bytes, token);
        var receipt = await writer.CommitAsync(cancellationToken: token);
        context.Data.Attach(receipt.ArtifactId);
        return TestValue.Artifact(receipt.ArtifactId.ToString());
    }

    internal static Trace? ReadTrace(TestDataStore data, TestRunResult result) => ReadTraces(data, result).FirstOrDefault();

    internal static IEnumerable<Trace> ReadTraces(TestDataStore data, TestRunResult result)
    {
        string format = result.PlanId switch
        {
            Visual.VisualRun.PlanId => VisualWave, "script-bench" => ScriptWave, _ => "ScpiFloat64LE/v1"
        };
        foreach (var step in result.Steps)
        {
            var raw = step.Outputs.GetValueOrDefault(format is VisualWave or ScriptWave ? "wave" : "raw");
            if (raw?.Kind == TestValueKind.Artifact)
                yield return ReadCapture(data, result, step, format, Guid.Parse(raw.Text!));
        }
    }

    private static Trace ReadCapture(TestDataStore data, TestRunResult result, TestStepResult step, string format, Guid source)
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
            ScriptWave => count is >= 2 and <= 1024,
            _ => count == 256 && meta["unit"].Text == "V"
        };
        if (!valid) throw new InvalidDataException("波形元数据与步骤不符。");
        string label = step.Outputs.GetValueOrDefault(format == VisualWave ? "title" : "label")?.Text ?? "";
        using var binary = new BinaryReader(reader.Stream);
        string? clock = meta.GetValueOrDefault("clock")?.Text;
        double first = meta.GetValueOrDefault("firstSample")?.Number ?? 0;
        if (!double.IsFinite(meta["samplePeriod"].Number) || !double.IsInteger(meta["sampleCount"].Number) ||
            string.IsNullOrWhiteSpace(meta["unit"].Text) || !double.IsInteger(first) || first is < 0 or > int.MaxValue ||
            clock != null && (!Scripts.LabPlan.Name(clock) || !meta.ContainsKey("firstSample")) ||
            clock == null && meta.ContainsKey("firstSample"))
            throw new InvalidDataException("波形采样元数据不完整。");
        var values = new double[(int)meta["sampleCount"].Number];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = binary.ReadDouble();
            if (!double.IsFinite(values[i])) throw new InvalidDataException("采样值无效。");
        }
        return new(source, values, meta["samplePeriod"].Number, meta["unit"].Text!,
            meta.GetValueOrDefault("channel")?.Text ?? "", clock, (int)first, result.StationRunId, label);
    }
}
