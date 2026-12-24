using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Ate.Components;
using Ate.Instruments.Fy3900;
using Ate.Instruments.Zus;
using Ate.Outputs;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Bench.Fy3900Direct;

public sealed record DirectReading(string Id, string Signal, double Hz, double Vpp, double Rms, double Mean,
    double PositiveDuty, double? PlateauDifferenceV, string[] Failed)
{
    public bool Passed => Failed.Length == 0;
}

/// <summary>Every WFM gets its own clock. The Visual project remeasures the original samples.</summary>
public sealed class DirectReplay(DirectPlan plan, string directory)
{
    private readonly List<SignalRecord> _records = [];
    private readonly List<TestValue> _rows = [];
    private readonly List<Block> _blocks = [];
    private readonly List<DirectReading> _results = [];
    private readonly Dictionary<string, (double Value, TestVerdict Verdict)> _checks = [];
    public IReadOnlyList<DirectReading> Results => _results;

    public async Task AddAsync(int group, SignalPair target, ZusWaveform ch3, ZusWaveform ch4, CancellationToken token)
    {
        string id = $"g{group}";
        _blocks.Add(new(id, BlockKind.Group, group == 0 ? "初始状态与接线核对" : $"第 {group} 组 · 双通道直连"));
        await Add(id, 3, target.Afg1, ch3, token);
        await Add(id, 4, target.Afg2, ch4, token);
    }

    private async Task Add(string group, int input, SignalSetting setting, ZusWaveform wave, CancellationToken token)
    {
        var timing = WaveTiming.Measure(wave.Samples.Span, wave.SampleRateHz, wave.Statistics, token)
            ?? throw new InvalidDataException($"CH{input} 没有足够的有效周期。");
        var checks = plan.Checks(input, setting, wave, timing);
        bool sine = setting.Wave == Shape.Sine;
        string id = group + "ch" + input, route = $"AFG{input-2} → CH{input} · {(sine ? "正弦" : "矩形")}";
        string level = FormattableString.Invariant($"{setting.Hertz / 1000.0:0.###} kHz · {setting.Vpp:0.###} Vpp");
        string label = $"{route}  {level}";
        string filename = id + ".wfm", file = Path.Combine(directory, filename);
        await wave.SaveAsync(file, token);
        await using var raw = File.OpenRead(file);
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(raw, token));
        var data = Compress(wave.Samples.Span, token);
        string condition = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(setting, DirectPlan.Json)));
        _records.Add(new(id, filename, "CH" + input, hash, condition, wave.Samples.Length, wave.FirstSeconds * 1000,
            1000 / wave.SampleRateHz, [new("voltage", "V", "CH" + input, "V", 1, 0)], data,
            Convert.ToHexString(SHA256.HashData(data))));
        string reference = $"direct/{id}/voltage";
        _rows.Add(TestValue.Record(new Dictionary<string, TestValue>
        {
            ["id"] = TestValue.String(id), ["conditions"] = TestValue.String(label),
            ["voltage"] = TestValue.String(reference)
        }));
        _blocks.Add(new(id, BlockKind.Group, route, group));
        _blocks.Add(new(id + "wave", BlockKind.Channel, level, id, Unit:"V", Values:reference));
        var stats = wave.Statistics;
        foreach (var item in checks)
        {
            var (key, name, kind, unit, measured, low, high) = item;
            string check = id + key + "Check";
            string stage = group == "g0" ? "初始" : "组" + group[1..];
            _blocks.Add(new(id + key, kind, name, id, id + "wave", Unit:unit));
            _blocks.Add(new(check, BlockKind.Check, $"{stage} CH{input} {name}", id, id + key,
                Unit:unit, Low:low, High:high));
            _checks.Add(check, (measured, item.Passed ? TestVerdict.Pass : TestVerdict.Fail));
        }
        var failed = checks.Where(c => !c.Passed).Select(c => c.Name).ToArray();
        var reading = new DirectReading(id, label, timing.FrequencyHz, stats.PeakToPeak!.Value, stats.Rms!.Value,
            stats.Mean!.Value, timing.DutyCyclePercent, sine ? null : PlateauDifference(wave.Samples.Span), failed);
        _results.Add(reading);
        Console.WriteLine($"{id}  {label}   实测 {reading.Hz:F2} Hz  {reading.Vpp:F4} Vpp  {reading.Rms:F4} Vrms  " +
            $"{reading.PositiveDuty:F2}%  {(reading.Passed ? "通过" : "超限 " + string.Join("、", failed))}");
    }

    // Diagnostic for zero-offset rectangular signals. Spikes remain in the measured Vpp and its verdict.
    private static double? PlateauDifference(ReadOnlySpan<double> samples)
    {
        var sorted = samples.ToArray();
        Array.Sort(sorted);
        int positive = Array.FindIndex(sorted, v => v > 0);
        int negative = Array.FindLastIndex(sorted, v => v < 0);
        if (positive < 0 || negative < 0) return null;
        return Median(sorted.AsSpan(positive)) - Median(sorted.AsSpan(0, negative + 1));

        static double Median(ReadOnlySpan<double> data) => data[(data.Length - 1) / 2] / 2 + data[data.Length / 2] / 2;
    }

    private static byte[] Compress(ReadOnlySpan<double> samples, CancellationToken token)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen:true))
        {
            Span<byte> buffer = stackalloc byte[8192];
            while (!samples.IsEmpty)
            {
                token.ThrowIfCancellationRequested();
                int n = Math.Min(samples.Length, buffer.Length / 8);
                for (int i = 0; i < n; i++)
                    BinaryPrimitives.WriteDoubleLittleEndian(buffer[(i * 8)..], samples[i]);
                z.Write(buffer[..(n * 8)]);
                samples = samples[n..];
            }
        }
        return output.ToArray();
    }

    public VisualProject Project()
    {
        var type = new OutputType("direct", "records", 1, OutputKind.Table)
        {
            RowKey = "id", StableRows = true,
            Fields = [new("id", "记录", OutputType.Basic(OutputKind.Identifier)),
                new("conditions", "信号与接线", OutputType.Basic(OutputKind.Text)),
                new("voltage", "电压", OutputType.Channel("V"))]
        };
        return new("FY3900_Direct", _blocks.ToArray(), RunPackage.VisualReaderVersion)
        {
            FaultStation = "", Model = "FY3900",
            Operator = OperatorPlan.Default with { Caption = "FY3900 双路直连 · 记录复算", StartLabel = "复算记录" },
            Tables = [new("direct", "直连波形", type, TestValue.List(_rows), _records.ToArray())]
        };
    }

    public async Task<bool> EvaluateAsync(CancellationToken token)
    {
        plan.Write(directory, "measurements.json", _results);
        var project = Project();
        project.Save(Path.Combine(directory, "FY3900_Direct.atevis"), false);
        string package = RunPackage.Publish(directory, project);
        var station = new StationProfile(["A"], StationMode.Batch, 1, []);
        station.Save(Path.Combine(directory, "direct.atestations"));
        using var runner = RunPackage.Open(package).WithStations(station);
        var batch = await runner.RunAsync(Path.Combine(directory, "history"), [new("A", "DIRECT-REPLAY")], token);
        if (batch.DataFile is not { Saved: true })
            throw new IOException(batch.DataFile?.Message ?? "未生成回放历史数据文件。");
        var run = batch.Results.Single();
        if (run.State != TestRunState.Completed || !run.EvidenceComplete || run.Steps.Count != _blocks.Count ||
            run.Verdict != (_results.All(r => r.Passed) ? TestVerdict.Pass : TestVerdict.Fail))
            throw new InvalidDataException("回放与采集结果不一致或记录不完整。" + string.Join(" ", run.Errors));
        var steps = run.Steps.ToDictionary(s => s.Outputs["node"].Text!);
        foreach (var (key, expected) in _checks)
        {
            if (!steps.TryGetValue(key, out var step) || step.Verdict != expected.Verdict ||
                Math.Abs(step.Outputs["value"].Number - expected.Value) > 1e-9 * Math.Max(1, Math.Abs(expected.Value)))
                throw new InvalidDataException($"复算数值或判定与原始波形不符，步骤 {key}。");
        }
        Console.WriteLine($"Studio 工程复算    {run.Verdict}    {_records.Count} 路记录    {_checks.Count} 项判定");
        return run.Verdict == TestVerdict.Pass;
    }
}
