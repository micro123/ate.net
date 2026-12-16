using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate.Components;

internal static class InspectionResults
{
    internal static OutputType Result(OutputType samples) => new(samples.Owner,"result_"+samples.Key,samples.Version,OutputKind.Record)
    {
        Fields=[new("verdict","项目结论",OutputType.Basic(OutputKind.Verdict)),
            new("readings","判定明细",Readings),new("cases","工况记录",samples)]
    };

    private static OutputType Text => OutputType.Basic(OutputKind.Text);
    private static OutputType Readings => new("ate","observations",1,OutputKind.Table)
    {
        RowKey="key", Fields=[new("key","序号",OutputType.Basic(OutputKind.Identifier)),new("name","测项",Text),
            new("rule","判据或依据",Text),new("verdict","状态",OutputType.Basic(OutputKind.Verdict)),
            new("number","数值",OutputType.Basic(OutputKind.Number),Nullable:true),
            new("unit","单位",Text),new("text","说明",Text),new("source","来源",Text)]
    };

    internal static TestValue Encode(IEnumerable<ComponentLine> lines,TestVerdict state,TestValue records) =>
        TestValue.Record(new Dictionary<string,TestValue>
        {
            ["verdict"]=TestValue.String(state.ToString()),["readings"]=TestValue.List(lines.Select(l => l.Encode())),
            ["cases"]=records
        });

    internal static ComponentResult Bind(ComponentResult result,TestValue rows)
    {
        var fields = result.Values["result"].Fields;
        var lines = ComponentLine.Read(new Dictionary<string,TestValue> { ["observations"]=fields["readings"] }).ToArray();
        var state = ComponentResult.Overall(lines.Select(l => l.Verdict));
        if (state == TestVerdict.NotEvaluated) state = TestVerdict.Indeterminate;
        if (!rows.Equals(fields["cases"]) || fields["verdict"].Text != state.ToString() || result.Verdict != state)
            throw new InvalidDataException("检测明细与原始记录或整体判定不符");
        return result with { Lines=lines };
    }
}
