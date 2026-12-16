using SimpleSharp.TestEngine;

namespace Ate.Visual;

internal sealed record PcsFinding(string Name, string Rule, TestVerdict Verdict = TestVerdict.NotEvaluated,
    double? Value = null, string Unit = "", string Text = "")
{
    internal bool Reviewable { get; init; }
    internal string Status => Verdict switch
    {
        TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", TestVerdict.Indeterminate => "待复核", _ => "仅记录"
    };

    internal string Reading => Value is { } v ? $"{v:G7} {Unit}" : Text;

    internal static TestParameter Schema { get; } = new("findings", TestValueKind.Array, false,
        Element: new("row", TestValueKind.Record, Members: [
            new("name", TestValueKind.Text), new("rule", TestValueKind.Text), new("status", TestValueKind.Text),
            new("value", TestValueKind.Number, Nullable: true), new("unit", TestValueKind.Text), new("text", TestValueKind.Text)
        ]));

    internal TestValue Encode() => TestValue.Record(new Dictionary<string, TestValue>
    {
        ["name"] = TestValue.String(Name), ["rule"] = TestValue.String(Rule), ["status"] = TestValue.String(Verdict.ToString()),
        ["value"] = Value is { } v ? TestValue.Numeric(v) : TestValue.Null, ["unit"] = TestValue.String(Unit), ["text"] = TestValue.String(Text)
    });

    internal static IEnumerable<PcsFinding> Read(IReadOnlyDictionary<string, TestValue> outputs)
    {
        if (!outputs.TryGetValue("findings", out var findings)) yield break;
        foreach (var item in findings.Items)
        {
            var f = item.Fields;
            yield return new(f["name"].Text!, f["rule"].Text!, Enum.Parse<TestVerdict>(f["status"].Text!),
                f["value"].Kind == TestValueKind.Null ? null : f["value"].Number, f["unit"].Text!, f["text"].Text!);
        }
    }

    internal static TestVerdict Overall(IEnumerable<PcsFinding> rows)
    {
        var states = rows.Select(r => r.Verdict).ToHashSet();
        if (states.Contains(TestVerdict.Fail)) return TestVerdict.Fail;
        return states.Contains(TestVerdict.Indeterminate) || !states.Contains(TestVerdict.Pass)
            ? TestVerdict.Indeterminate : TestVerdict.Pass;
    }
}

public sealed partial record PcsPlan
{
    public static Block Inspection(int number, string? id = null)
    {
        var item = PcsCatalog.Item(number);
        return new(id ?? "pcs" + number, BlockKind.Inspection, item.Title, Values: number.ToString());
    }

    internal static ReportTemplate StandardReport => ReportTemplate.Default with
    {
        Title = "储能变流器检测记录 · 仅供复核", PageSize = 10, Decimals = 4,
        Fields = ReportTemplate.Default.Fields.Select(f => f with { Visible = f.Key is "station" or "start" or "finish" }).ToArray(),
        Footer = "GB/T 34133—2023  ·  GB/T 34120—2023    仿真与回放不作为实物放行依据"
    };

    public VisualProject Create(string name, IEnumerable<int>? selection = null) =>
        new(name, (selection ?? Listed.Select(i => i.Number)).Select(n => Inspection(n)).ToArray())
        {
            Model = "PCS", Pcs = this, FaultStation = "", TimeoutMinutes = 180,
            Template = StandardReport
        };

    internal PcsFinding[] Evaluate(PcsItem item, CancellationToken token)
    {
        return Review(item, Calculate(item, token));
    }

    internal PcsFinding[] Calculate(PcsItem item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Cases.Any(c => c.Item == item.Number))
        {
            var report = new List<PcsFinding>();
            var expected = Preset(item.Number);
            switch (item.Number)
            {
                case 3: AnalyzeRecords(report, expected, token, AnalyzeStart); break;
                case >= 4 and <= 9:
                    AnalyzeRecords(report, expected, token, AnalyzeInformation);
                    report.Add(External(item.Title, "按检查单核实接口、状态含义与原始证据"));
                    break;
                case 10: AnalyzeRecords(report, expected, token, AnalyzeOutput); break;
                case 11: AnalyzeRecords(report, expected, token, AnalyzeActive); break;
                case 12 or 13: AnalyzeRecords(report, expected, token, AnalyzeFrequency); break;
                case 14: AnalyzeRecords(report, expected, token, AnalyzeReactive); break;
                case 15: AnalyzeRecords(report, expected, token, AnalyzeOverload); break;
                case 16: AnalyzeRecords(report, expected, token, AnalyzeReversal); break;
                case 17: AnalyzeTransfer(report, expected,token); break;
                case 18 or 19: AnalyzeRipple(report, expected,token); break;
                case >= 20 and <= 24 or 26 or 57: AnalyzeRecords(report, expected, token, AnalyzeQuality); break;
                case 25: AnalyzeRecords(report, expected, token, AnalyzeFlicker); break;
                case 27 or 28 or 29: AnalyzeRide(report, expected, token); break;
                case 30 or 31 or 32: AnalyzeRecords(report, expected, token, AnalyzeAdaptation); break;
                case 33: AnalyzeRecords(report, expected, token, AnalyzeIsland); break;
                case 34 or 35: AnalyzePower(report, expected); break;
                case 36: AnalyzeNoise(report, expected,token); break;
                case 56: AnalyzeRecords(report, expected, token, AnalyzeAuxiliary); break;
            }
            if (report.Count != 0)
            {
                if (item.Qualification(this) is { } reason) report.Add(Pending(item.Title, reason));
                if (item.Number <= 56 && !item.Listed(Mode, false) && !(item.Number is 21 or 23 && Mode == "并网型"))
                    report.Add(Pending(item.Title, "请核对此项目在当前运行方式下的适用性"));
                if (Cases.Where(c => c.Item == item.Number && c.Capture != null)
                    .Select(c => c.Capture!.Source).Distinct().Count() > 1)
                    report.Add(Pending(item.Title, "各工况数据来源不一致"));
                if (Cases.Any(c => c.Item == item.Number && !expected.Any(p => Matches(c, p))))
                    report.Add(Pending(item.Title, "有额外或已修改工况，请复核适用性"));
            }
            else if (item.Qualification(this) is { } qualification) report.Add(Pending(item.Title, qualification));
            else report.Add(Pending(item.Title, "缺少标准项目的检查证据") with { Reviewable = true });
            if (Cases.Any(c => c.Item == item.Number && c.Capture is { Source: "回环" }))
                report.Add(Pending(item.Title, "本机回环仅验证通信"));
            if (Cases.Any(c => c.Item == item.Number && c.Capture?.Timing != null && c.Input?.Protocol != PcsProtocol.TimedTcp))
                report.Add(Pending(item.Title, "接收时刻无法证明仪器硬件同步"));
            AddRules(report,item.Number,token);
            return report.ToArray();
        }
        return [new($"{item.Method}  {item.Title}", $"34120 §{item.Requirement}",
            TestVerdict.Indeterminate, Text: item.Qualification(this) ?? "缺少检测记录")];
    }

    internal void AddRules(List<PcsFinding> report,int number,CancellationToken token)
    {
        foreach (var c in Cases.Where(c => c.Item == number && c.Rules.Length > 0))
        {
            if (c.Capture == null) { report.Add(Pending(c.Id, "自定义判据缺少记录")); continue; }
            var data = c.Capture.Unpack(c, token);
            foreach (var rule in c.Rules)
            {
                token.ThrowIfCancellationRequested();
                report.Add(rule.Evaluate(data, token));
            }
        }
    }
}
