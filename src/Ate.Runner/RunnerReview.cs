using SimpleSharp.Gui;

namespace Ate.Runner;

// Presentation only. A row describing a stopped run carries no invented reading
// or limits. A station with partial measurements keeps both kinds of rows.
internal sealed record ReviewLine(string Station, string Serial, string Status, string Item,
    string Reading, string Rule, bool IsDiagnostic, string Load = "", string Deviation = "")
{
    internal string ShortItem => Load != "" && Item.LastIndexOf(" / ", StringComparison.Ordinal) is >= 0 and var slash
        ? Item[(slash + 3)..] : Item;

    internal int Priority => Status switch
    {
        "异常" or "未完成" => 0,
        "待复核" or "已取消" => 1,
        "超限" => 2,
        _ => 3
    };
    internal bool Attention => Priority < 3;

    internal static ReviewLine[] For(IEnumerable<RunnerStation> stations)
    {
        // Keep the package's scan order within each severity, regardless of
        // the order in which the concurrent workers returned their results.
        return stations.SelectMany(ForStation).OrderBy(row => row.Priority).ToArray();
    }

    private static IEnumerable<ReviewLine> ForStation(RunnerStation station)
    {
        var result = station.Result;
        if (result == null)
        {
            if (station.Job.Finished)
                yield return new(station.Id, station.Serial, "未完成", Brief(station.Job.Status), "", "", true);
            yield break;
        }

        if (result.Status is not ("合格" or "超限") || result.Rows.Length == 0 ||
            result.Status == "超限" && result.Rows.All(x => x.Row.Status != "超限"))
            yield return new(station.Id, station.Serial, result.Status, Reason(result), "", "", true);
        foreach (var (row, load, deviation) in result.Rows)
            yield return new(station.Id, station.Serial, row.Status, row.Label, row.Reading, row.Rule, false, load, deviation);
    }

    // Jint appends the first stack frame to the same line as the message.
    // Keep that trace in the transcript, not in a fixed-height table cell.
    private static string Brief(string diagnostic)
    {
        var line = diagnostic.AsSpan().Trim();
        int end = line.IndexOfAny('\r', '\n');
        if (end >= 0) line = line[..end].TrimEnd();
        const string worker = "脚本进程  ";
        if (!line.StartsWith(worker, StringComparison.Ordinal)) return line.ToString();
        var message = line[worker.Length..];
        int file = message.IndexOf("  ", StringComparison.Ordinal);
        if (file > 0 && message[..file].EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            message = message[(file + 2)..];
        int frame = message.IndexOf("    at ", StringComparison.Ordinal);
        if (frame >= 0) message = message[..frame];
        return message.Trim().IsEmpty ? line.ToString() : message.Trim().ToString();
    }

    internal static string Reason(StationResult result) =>
        result.Diagnostic.Length > 0 ? Brief(result.Diagnostic) : result.Status switch
        {
            "异常" => "执行异常，请查看运行记录",
            "已取消" => "运行已取消",
            "待复核" when result.Coverage != null => $"已测 {result.Coverage}，整套未判定",
            "待复核" => "结果或记录需复核",
            "超限" => "综合判定超限，请查看运行记录",
            _ => "无测量读数"
        };
}

internal readonly record struct RunnerTone(Color Ink, Color Fill)
{
    internal static readonly RunnerTone Neutral = new(Color.FromRgb(0x495E74), Color.FromRgb(0xEDF2F7));
    internal static readonly RunnerTone Active = new(Color.FromRgb(0x075FAB), Color.FromRgb(0xE3F0FF));
    internal static readonly RunnerTone Pass = new(Color.FromRgb(0x087253), Color.FromRgb(0xE0F5EC));
    internal static readonly RunnerTone Fail = new(Color.FromRgb(0xAD1933), Color.FromRgb(0xFCE7EB));
    internal static readonly RunnerTone Warning = new(Color.FromRgb(0x925006), Color.FromRgb(0xFFF0D2));

    internal static RunnerTone For(string status) => status switch
    {
        "合格" => Pass,
        "超限" or "重号" => Fail,
        "待复核" or "异常" or "未完成" or "未接纳" or "已取消" => Warning,
        "运行中" or "排队中" or "等待仪器" or "已录入" or "待确认" or "就绪" => Active,
        _ => Neutral
    };
}
