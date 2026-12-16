using SimpleSharp.TestEngine;

namespace Ate.Visual;

internal sealed record PcsFinding(string Name, string Rule, TestVerdict Verdict = TestVerdict.NotEvaluated,
    double? Value = null, string Unit = "", string Text = "")
{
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

    public VisualProject Create(string name, IEnumerable<int>? selection = null) =>
        new(name, (selection ?? Listed.Select(i => i.Number)).Select(n => Inspection(n)).ToArray())
        {
            Model = "PCS", Pcs = this, FaultStation = "", TimeoutMinutes = 180,
            Template = ReportTemplate.Default with
            {
                Title = "储能变流器检测记录 · 仅供复核", PageSize = 10, Decimals = 4,
                Footer = "GB/T 34133—2023  ·  GB/T 34120—2023    仿真与回放不作为实物放行依据"
            }
        };

    internal PcsFinding[] Evaluate(PcsItem item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return [new($"{item.Method}  {item.Title}", $"34120 §{item.Requirement}",
            TestVerdict.Indeterminate, Text: item.Qualification(this) ?? "缺少检测记录")];
    }
}
