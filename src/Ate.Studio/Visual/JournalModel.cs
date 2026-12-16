using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Mvvm;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed record JournalEntry(int Index, string Time, string Path, string Title, string Value, string Status,
    string Elapsed, Color Ink, string Detail);

public sealed partial class JournalModel : ObservableObject
{
    [Observable] private DataGridColumn[] _columns = [];
    [Observable] private JournalEntry[] _lines = [];
    [Observable] private string _detail = "";
    [Observable] private string _count = "";
    private readonly JournalEntry[] _steps, _events;
    public string Identity { get; }
    internal string Station { get; }

    internal JournalModel(ArchivedRun record)
    {
        var run = record.Run;
        Station = run.StationId;
        var id = PlanIdentity.Of(run);
        Identity = $"{id.Project}  v{id.Version}    工位 {run.StationId}    {run.DutId}    " +
            $"{run.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}    {record.Evidence}";
        _steps = run.Steps.Select(Step).ToArray();
        _events = record.Journal.Select((item, i) => new JournalEntry(i, $"{item.Utc.ToLocalTime():HH:mm:ss.fff}",
            item.Invocation?.StepPath ?? "—", item.Kind, item.Message, $"#{item.Sequence}", "",
            Color.FromRgb(0x31506B), record.Events[i])).ToArray();
        Filter(false, "");
    }

    private static JournalEntry Step(TestStepResult step, int i)
    {
        var output = step.Outputs;
        string title = output.GetValueOrDefault("title")?.Text ?? output.GetValueOrDefault("label")?.Text ?? "—";
        string t = step.RetiredAtUtc is { } end ? end.ToLocalTime().ToString("HH:mm:ss.fff") : "—";
        string value = output.TryGetValue("value", out var n) ? $"{n.Number:G7} {output.GetValueOrDefault("unit")?.Text}" : "—";
        string state = step.State switch
        {
            TestStepState.Completed => step.Verdict switch
            {
                TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", TestVerdict.Indeterminate => "待复核",
                _ => output.Count == 0 ? "无输出" : "已执行"
            },
            TestStepState.Error => "错误", TestStepState.Cancelled => "已取消",
            TestStepState.TimedOut => "超时", TestStepState.Disabled => "已禁用", _ => "跳过"
        };
        var ink = Color.FromRgb(state switch
        {
            "超限" or "错误" or "超时" => 0xB42F20u, "待复核" => 0x925100u, "合格" => 0x086B56u, _ => 0x31506Bu
        });
        string path = step.Invocation.StepPath;
        string detail = $"{path}    {title}    {value}    {step.State} / {step.Verdict}    {step.Invocation.InvocationId:N}";
        return new(i, t, path, title, value, state, $"{step.Elapsed.TotalMilliseconds:F2}", ink, detail);
    }

    internal void Resize(bool events, float width)
    {
        float extra = Math.Max(0, width - 646);
        Columns = [new("time", events ? "发生时间" : "完成时间", 115), new("path", "路径", 98),
            new("title", events ? "事件类型" : "步骤", 120 + extra * .4f),
            new("value", events ? "消息" : "读数", 130 + extra * .6f), new("state", events ? "序号" : "结果", 78),
            new("elapsed", events ? "" : "耗时 ms", 86)];
    }

    internal void Filter(bool events, string query)
    {
        var all = events ? _events : _steps;
        Lines = query.Trim() is { Length: > 0 } text
            ? all.Where(e => $"{e.Time} {e.Status} {e.Detail}".Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray()
            : all;
        Count = $"{Lines.Length} / {all.Length} 条";
        Detail = Lines.FirstOrDefault()?.Detail ?? "没有匹配的记录";
    }
}
