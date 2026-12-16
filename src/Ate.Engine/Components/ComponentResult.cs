using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate.Components;

// Report and monitor consume persisted facts. Neither resolves nor executes the originating algorithm.
internal sealed record ComponentLine(string Key, string Name, string Unit, double? Number, string Text,
    string Rule, TestVerdict Verdict, string Source = "")
{
    internal static TestVerdict ScalarVerdict(IReadOnlyDictionary<string,TestValue> values, TestVerdict verdict) =>
        values.GetValueOrDefault("primaryVerdict")?.Text is { } primary ? Enum.Parse<TestVerdict>(primary) : verdict;

    internal string Status => Verdict switch
    {
        TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", TestVerdict.Indeterminate => "待复核", _ => "仅记录"
    };
    internal string Reading => Number is { } value ? $"{value:G7} {Unit}" : Text;
    internal static TestParameter Schema => new("observations",TestValueKind.Array,false,Element:
        new("observation",TestValueKind.Record,Members:[new("key",TestValueKind.Text),new("name",TestValueKind.Text),
            new("unit",TestValueKind.Text),new("number",TestValueKind.Number,Nullable:true),new("text",TestValueKind.Text),
            new("rule",TestValueKind.Text),new("verdict",TestValueKind.Text),new("source",TestValueKind.Text)]));
    internal TestValue Encode() => TestValue.Record(new Dictionary<string,TestValue>
    {
        ["key"]=TestValue.String(Key), ["name"]=TestValue.String(Name), ["unit"]=TestValue.String(Unit),
        ["number"]=Number is { } n ? TestValue.Numeric(n) : TestValue.Null, ["text"]=TestValue.String(Text),
        ["rule"]=TestValue.String(Rule), ["verdict"]=TestValue.String(Verdict.ToString()), ["source"]=TestValue.String(Source)
    });

    internal static IEnumerable<ComponentLine> Read(IReadOnlyDictionary<string,TestValue> fields)
    {
        if (!fields.TryGetValue("observations",out var data) &&
            (!fields.ContainsKey("basis") || !fields.TryGetValue("out_result",out var result) ||
                !result.Fields.TryGetValue("readings",out data))) yield break;
        foreach (var row in data.Items)
        {
            string Get(string key) => row.Fields[key].Text!;
            var num = row.Fields["number"];
            yield return new(Get("key"),Get("name"),Get("unit"),num.Kind == TestValueKind.Number ? num.Number : null,
                Get("text"),Get("rule"),Enum.Parse<TestVerdict>(Get("verdict")),Get("source"));
        }
    }
}

internal sealed record ComponentResult(IReadOnlyDictionary<string,TestValue> Values, TestVerdict Verdict)
{
    internal string[] Diagnostics { get; init; } = [];
    internal ComponentLine[] Lines { get; init; } = [];
    internal OutputNotice[] Notices { get; init; } = [];
    internal static TestParameter NoticePort => new("notices",TestValueKind.Array,false,Element:
        new("notice",TestValueKind.Record,Members:[new("message",TestValueKind.Text),new("table",TestValueKind.Text),
            new("rows",TestValueKind.Array,Element:new("row",TestValueKind.Text))]));
    internal TestValue EncodeNotices() => TestValue.List(Notices.Select(n => TestValue.Record(new Dictionary<string,TestValue>
    {
        ["message"]=TestValue.String(n.Message),["table"]=TestValue.String(n.Table),["rows"]=TestValue.List(n.Rows.Select(TestValue.String))
    })));
    internal static OutputNotice[] ReadNotices(IReadOnlyDictionary<string,TestValue> fields) =>
        fields.GetValueOrDefault("notices")?.Items.Select(n => new OutputNotice(n.Fields["message"].Text!,n.Fields["table"].Text!,
            n.Fields["rows"].Items.Select(s => s.Text!).ToArray())).ToArray() ?? [];
    internal string Problem => Lines.FirstOrDefault(l => l.Verdict == TestVerdict.Indeterminate &&
        !Notices.Any(n => n.Message.Contains(l.Text,StringComparison.Ordinal)))?.Text ?? "";
    internal static TestVerdict Overall(IEnumerable<TestVerdict> verdicts)
    {
        var set = verdicts.ToHashSet();
        return set.Contains(TestVerdict.Fail) ? TestVerdict.Fail :
            set.Contains(TestVerdict.Indeterminate) ? TestVerdict.Indeterminate :
            set.Contains(TestVerdict.Pass) ? TestVerdict.Pass : TestVerdict.NotEvaluated;
    }

    internal ComponentResult BindReport(ComponentDefinition node, ComponentCall call, string title)
    {
        var result = new List<ComponentLine>(Lines);
        foreach (var port in node.Outputs) port.Type.Project(Values[port.Key]);
        foreach (var item in node.Report)
        {
            if (item.Output == call.Primary && item.Path == "") continue; // published as a native scalar result
            var port = node.Outputs.Single(p => p.Key == item.Output);
            var root = new OutputCell(port.Type,Values[port.Key]);
            void Append(OutputCell cell,string path,string key,string label)
            {
                if (cell.Type.Kind == OutputKind.Table)
                {
                    foreach (var row in cell.Value?.Items ?? [])
                    {
                        string id = row.Fields[cell.Type.RowKey!].Text!;
                        Append(cell.Row(id),path,key + "/" + id,label + " · " + id);
                    }
                    return;
                }
                if (path != "")
                {
                    int i = path.IndexOf('.');
                    Append(cell.Field(i < 0 ? path : path[..i]),i < 0 ? "" : path[(i+1)..],key,label);
                    return;
                }
                bool reading = cell.Type.Kind == OutputKind.Measurement;
                var value = reading ? cell.Field("value").Value : cell.Value;
                string Text(string field) => cell.Field(field).Value?.Text ?? "";
                var verdict = reading && Enum.TryParse<TestVerdict>(Text("verdict"),out var state) ? state :
                    cell.HasValue ? TestVerdict.NotEvaluated : TestVerdict.Indeterminate;
                result.Add(new(key,label,cell.Type.Unit,value?.Kind == TestValueKind.Number ? value.Number : null,
                    value?.Text ?? "缺少读数",reading ? Text("reason") : "",verdict,reading ? Text("source") : ""));
            }
            Append(root,item.Path,item.Output + (item.Path == "" ? "" : "." + item.Path),title + " · " + item.Label);
        }
        return this with { Lines=result.ToArray() };
    }
}
