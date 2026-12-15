using SimpleSharp.TestEngine;

namespace Ate;

public sealed record MeasurementLimit(string Id, decimal Low, decimal High);
public sealed record MeasurementResult(string Id, string Unit, double Value, double Low, double High, TestVerdict Verdict);
public sealed record VerdictRow(TestVerdict Verdict, string Label, string Reading, string Rule)
{
    public string Status => Verdict switch { TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", _ => "待复核" };
}

public sealed record Metric(string Id, string Label, string Unit, decimal Low, decimal High, bool Load = false)
{
    public MeasurementLimit Default => new(Id, Low, High);
    public string Step => "check-" + Id;

    public static readonly IReadOnlyList<Metric> All = Array.AsReadOnly<Metric>([
        new("span", "峰峰值", "V", 6, 7),
        new("mean", "平均值", "V", -0.1m, 0.1m),
        new("minimum", "最小值", "V", -3.5m, -3),
        new("maximum", "最大值", "V", 3, 3.5m),
        new("current", "负载电流", "mA", 20, 25, true),
        new("power", "负载功率", "mW", 50, 60, true)
    ]);

    private static TestBinding Output(string step, string port) => new(TestBindingSource.Output, Name: port, Step: step);
    private static TestBinding Literal(decimal value, string unit) => new(TestBindingSource.Literal, TestValue.Numeric((double)value, unit));

    public static void Append(ProductProgram program, List<TestStepDefinition> nodes, Dictionary<string, TestExport> exports)
    {
        if (program.Limits is not { Length: > 0 } limits) return;
        if (limits.Length > All.Count || limits.Any(l => l == null || !All.Any(m => m.Id == l.Id)) ||
            limits.Select(l => l.Id).Distinct().Count() != limits.Length)
            throw new InvalidDataException("判定项未知或重复。");
        if (program.UsesLoad)
        {
            if (program.Resistance is < 1 or > 10000) throw new InvalidDataException("负载阻值应为 1 至 10000 Ω。");
            nodes.Add(new() { Id = "load", TypeId = "ate.load", Title = "模拟阻性负载", DependsOn = ["statistics"],
                Arguments = new Dictionary<string, TestBinding> { ["rms"] = Output("statistics", "rms"),
                    ["resistance"] = Literal(program.Resistance, "Ohm") } });
        }
        foreach (var metric in All)
        {
            if (limits.SingleOrDefault(l => l.Id == metric.Id) is not { } limit) continue;
            if (limit.Low > limit.High || limit.Low < -100000 || limit.High > 100000 ||
                decimal.Round(limit.Low, 3) != limit.Low || decimal.Round(limit.High, 3) != limit.High)
                throw new InvalidDataException(metric.Label + "上下限无效。");
            string source = metric.Load ? "load" : "statistics";
            var args = new Dictionary<string, TestBinding>
            {
                ["low"] = Literal(limit.Low, metric.Unit), ["high"] = Literal(limit.High, metric.Unit),
                ["reading"] = Output(source, metric.Id == "span" ? "maximum" : metric.Id)
            };
            if (metric.Id == "span") args["offset"] = Output(source, "minimum");
            nodes.Add(new() { Id = metric.Step, TypeId = "ate." + metric.Step, Title = metric.Label,
                DependsOn = [source], Arguments = args });
            exports[metric.Id] = new(metric.Step, "value");
        }
    }

    public TestStepRegistration Registration()
    {
        TestParameter Port(string name) => new(name, TestValueKind.Number, Unit: Unit);
        var inputs = new List<TestParameter> { Port("reading"), Port("low"), Port("high") };
        if (Id == "span") inputs.Add(Port("offset"));
        return new("ate." + Step, 1, inputs, [Port("value")], () => new Compare(this));
    }

    private sealed class Compare(Metric metric) : ITestStep
    {
        public Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var args = context.Inputs;
            double value = args["reading"].Number - (args.GetValueOrDefault("offset")?.Number ?? 0);
            double low = args["low"].Number, high = args["high"].Number;
            if (!double.IsFinite(value) || low > high) throw new TestStepException("Range", "读数或限值无效。");
            bool pass = value >= low && value <= high;
            return Task.FromResult(new TestStepOutput(new Dictionary<string, TestValue>
            {
                ["value"] = TestValue.Numeric(value, metric.Unit)
            }, pass ? TestVerdict.Pass : TestVerdict.Fail,
                pass ? [] : [$"{metric.Label} {value:G8} {metric.Unit} 超出 [{low:G}, {high:G}]"]));
        }
    }

    public static VerdictRow[] Rows(TestRunResult run)
    {
        var lines = new List<VerdictRow>();
        void Add(TestVerdict verdict, string label, double value, string unit, string rule) =>
            lines.Add(new(verdict, label, $"{value:G7} {unit}", $"{rule} {unit}"));
        if (run.Steps.FirstOrDefault(s => s.Invocation.StepPath == "main/statistics") is { } stats &&
            stats.Outputs.TryGetValue("rms", out var rms) && stats.Inputs.TryGetValue("maximumRms", out var max))
            Add(stats.Verdict, "RMS", rms.Number, "V", $"≤ {max.Number:G}");
        foreach (var row in Results(run))
            Add(row.Verdict, All.Single(m => m.Id == row.Id).Label, row.Value, row.Unit, $"[{row.Low:G}, {row.High:G}]");
        return lines.OrderByDescending(line => line.Verdict == TestVerdict.Fail).ToArray();
    }

    public static string Note(TestRunResult run)
    {
        if (run.State != TestRunState.Completed)
            return $"运行未完成    {run.State}    " + (run.Errors.FirstOrDefault() ?? "请查看历史日志");
        if (run.Steps.FirstOrDefault(s => s.Invocation.StepPath == "main/load") is { } load &&
            load.Outputs.TryGetValue("mode", out var mode))
        {
            var state = mode.Text switch { "None" => "正常", "Open" => "开路", "HalfResistance" => "阻值减半", _ => "未知" };
            return $"模拟负载    标称 {load.Inputs["resistance"].Number:G} Ω    {state}";
        }
        return "";
    }

    public static IEnumerable<string> Describe(TestRunResult run)
    {
        foreach (var row in Rows(run)) yield return $"{row.Status}    {row.Label}    {row.Reading}    {row.Rule}";
        if (Note(run) is { Length: > 0 } note) yield return note;
    }

    // Read frozen inputs and verdicts, even if the current product has since changed.
    public static IEnumerable<MeasurementResult> Results(TestRunResult run)
    {
        foreach (var metric in All)
        {
            var step = run.Steps.FirstOrDefault(s => s.Invocation.StepPath == "main/" + metric.Step);
            if (step is { State: TestStepState.Completed } && step.Outputs.TryGetValue("value", out var value))
                yield return new(metric.Id, metric.Unit, value.Number, step.Inputs["low"].Number,
                    step.Inputs["high"].Number, step.Verdict);
        }
    }
}
