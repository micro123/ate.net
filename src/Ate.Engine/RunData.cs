using SimpleSharp.TestEngine;

namespace Ate;

public sealed record MeasurementResult(string Id, string Unit, double Value, double Low, double High, TestVerdict Verdict);
public sealed record VerdictRow(TestVerdict Verdict, string Label, string Reading, string Rule)
{
    public string Status => Verdict switch { TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", _ => "待复核" };
}

public sealed record StationInput(string Id, string Serial);
public sealed record Trace(Guid Source, double[] Samples, double Period, string Unit = "V");
public sealed record BatchResult(Guid Id, string Directory, IReadOnlyList<TestRunResult> Results,
    IReadOnlyDictionary<string, Trace> Traces);

internal static class RunData
{
    internal static void Validate(IReadOnlyList<StationInput> inputs)
    {
        if (!inputs.Select(input => input.Id).SequenceEqual(new[] { "A", "B", "C", "D" }) ||
            inputs.Any(input => string.IsNullOrWhiteSpace(input.Serial) || input.Serial.Length > 48 ||
                input.Serial != input.Serial.Trim() || input.Serial.Any(char.IsControl)) ||
            inputs.Select(input => input.Serial).Distinct(StringComparer.OrdinalIgnoreCase).Count() != inputs.Count)
            throw new ArgumentException("请检查工位及序列号。");
    }

    // ScpiFloat64LE/v1 records always contain 256 samples. Script captures carry a variable count.
    internal static Trace? ReadTrace(TestDataStore data, TestRunResult result)
    {
        bool script = result.PlanId == "script-bench";
        var raw = result.Steps.Select(s => s.Outputs.GetValueOrDefault(script ? "wave" : "raw"))
            .FirstOrDefault(v => v?.Kind == TestValueKind.Artifact);
        if (raw is null) return null;
        Guid source = Guid.Parse(raw.Text!);
        using var reader = data.OpenArtifact(source);
        var descriptor = reader.Artifact.Descriptor;
        var meta = descriptor.Metadata;
        if (descriptor.StationRunId != result.StationRunId || descriptor.Kind != TestDataKind.RawDevice ||
            descriptor.Source != (script ? "ScriptFloat64LE/v1" : "ScpiFloat64LE/v1") || meta is null ||
            (!script && meta["unit"].Text != "V") ||
            meta["samplePeriod"].Unit != "s" || meta["samplePeriod"].Number <= 0 ||
            (script ? meta["sampleCount"].Number is < 2 or > 1024 : meta["sampleCount"].Number != 256) ||
            reader.Stream.Length != meta["sampleCount"].Number * sizeof(double))
            throw new InvalidDataException("波形来源或格式与仿真程序不一致。");
        using var binary = new BinaryReader(reader.Stream);
        var values = new double[(int)meta["sampleCount"].Number];
        for (int i = 0; i < values.Length; i++) values[i] = binary.ReadDouble();
        return new(source, values, meta["samplePeriod"].Number, meta["unit"].Text!);
    }
}
