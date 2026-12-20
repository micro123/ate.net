using System.Globalization;
using System.Text;
using System.Text.Json;
using SimpleSharp.TestEngine;
using static Ate.DataFiles.DataContainer;

namespace Ate.DataFiles;

internal sealed record ReportRow(string Path, string Port, string Value, string Unit, string State, string Verdict);
internal sealed record LegacyData(string Description, MeasurementSeries[] Series, ReportRow[] Rows)
{
    private const string ReportHeader = "RunId,StationId,DutId,PlanId,PlanVersion,PlanHash,InvocationId,StepPath,Iteration,Attempt,State,Verdict,Port,Value,Unit,Diagnostics,Retest,InputOrigins,OutputOrigin,EvidenceComplete,MetadataOmitted";
    private const string MonitorHeader = "index,ordinal,completed_utc,value,unit,state,low,high,range_source,run_id,station,serial,source,series,name,invocation_id";
    private static readonly UTF8Encoding Utf8 = new(false,true);

    internal static LegacyData Read(string path, CancellationToken token = default)
    {
        using var file = File.OpenRead(path);
        Require(file.Length is > 0 and <= (256 << 20), "文件为空或超过导入限额");
        using var reader = new StreamReader(file, Utf8, false);
        if (reader.Peek() == '\ufeff') reader.Read();
        while (reader.Peek() >= 0 && char.IsWhiteSpace((char)reader.Peek())) reader.Read();
        if (reader.Peek() == '{')
        {
            Require(file.Length <= 16 << 20, "报告 JSON 超过 16 MiB");
            using var doc = JsonDocument.Parse(reader.ReadToEnd(), new() { MaxDepth = 64, AllowDuplicateProperties = false });
            return Report(doc.RootElement, token);
        }
        using var lines = Csv(reader, token).GetEnumerator();
        Require(lines.MoveNext(), "缺少表头");
        string header = string.Join(',', lines.Current);
        if (header == ReportHeader && lines.Current.Length == 21)
        {
            var rows = new List<ReportRow>();
            while (lines.MoveNext())
            {
                var row = lines.Current;
                Require(row.Length == 21 && Guid.TryParse(row[0],out _) && Guid.TryParse(row[6],out _));
                rows.Add(new(row[7],row[12],row[13],row[14],row[10],row[11]));
            }
            return new("报告 CSV · 输出为文本，未推断数值类型", [], [..rows]);
        }
        bool timed = header == MonitorHeader.Replace("ordinal","time_ms");
        Require(lines.Current.Length == 16 && (timed || header == MonitorHeader), "无法识别报告或监视 CSV 表头");
        var values = new List<double>();
        var positions = new List<double>();
        var verdicts = new List<TestVerdict>();
        string[]? first = null;
        double Number(string text)
        {
            Require(double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out double d) && double.IsFinite(d),
                "监视读数或坐标无效");
            return d;
        }
        while (lines.MoveNext())
        {
            var row = lines.Current;
            first ??= row;
            Require(row.Length == 16 && row[0] == values.Count.ToString(CultureInfo.InvariantCulture) &&
                row[4] == first[4] && row[6..15].SequenceEqual(first[6..15]), "监视序列身份、单位或范围不一致");
            double x = Number(row[1]);
            Require(positions.Count == 0 || (timed ? x > positions[^1] : x == positions[^1]+1));
            positions.Add(x);
            values.Add(Number(row[3]));
            verdicts.Add(row[5] switch
            {
                "Pass" => TestVerdict.Pass,
                "High" or "Low" or "Fail" => TestVerdict.Fail,
                "Review" => TestVerdict.Indeterminate,
                "Unrated" => TestVerdict.NotEvaluated,
                _ => throw new InvalidDataException("未知读数状态")
            });
        }
        if (first == null) throw new InvalidDataException("监视 CSV 没有读数");
        Require(first[8] is "" or "test" or "observation");
        LimitRange? range = first[8] == "" ? null : new(Number(first[6]), Number(first[7]));
        Require(range?.Valid != false);
        // Explicit coordinates only. A timestamp column does not establish a uniform sampling period.
        var series = new MeasurementSeries(first[13],first[14],first[4],[..values],limits:range,
            verdicts:first[8] == "observation" ? null : [..verdicts],start:positions[0],
            times:timed ? [..positions] : null, token:token);
        return new("监视 CSV · " + (timed ? "原始时间坐标" : "序号") +
            (series.ReviewBand ? " · 事后观察带" : ""), [series], []);
    }

    private static LegacyData Report(JsonElement root, CancellationToken token)
    {
        var result = root.GetProperty("Result");
        var id = result.GetProperty("StationRunId").GetGuid();
        Require(root.GetProperty("FormatVersion").GetInt32() == 1 &&
            root.GetProperty("Manifest").GetProperty("StationRunId").GetGuid() == id, "报告版本或清单不符");
        var rows = new List<ReportRow>();
        var readings = new Dictionary<(string Node,string Port,string Unit),List<double>>();
        foreach (var step in result.GetProperty("Steps").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var invocation = step.GetProperty("Invocation");
            Require(invocation.GetProperty("StationRunId").GetGuid() == id);
            string path = invocation.GetProperty("StepPath").GetString()!;
            var outputs = step.GetProperty("Outputs");
            string state = step.GetProperty("State").GetString()!;
            string verdict = step.GetProperty("Verdict").GetString()!;
            string Label(string name) => outputs.TryGetProperty(name,out var v) &&
                v.GetProperty("kind").GetString()=="Text" ? v.GetProperty("value").GetString()! : "";
            string node = Label("node") is { Length: > 0 } name ? name : path;
            if (!outputs.EnumerateObject().Any()) rows.Add(new(path, "", "", "", state, verdict));
            foreach (var port in outputs.EnumerateObject())
            {
                var value = port.Value;
                string? kind = value.GetProperty("kind").GetString();
                string unit = value.TryGetProperty("unit",out var u) ? u.GetString()! : port.Name == "value" ? Label("unit") : "";
                string text = kind == "Artifact" ? "附件未导入" : value.TryGetProperty("value",out var item) ? item.ToString() : "";
                rows.Add(new(path,port.Name,text,unit,state,verdict));
                if (kind != "Number" || state != "Completed") continue;
                var key = (node,port.Name,unit);
                if (!readings.TryGetValue(key, out var list)) readings.Add(key,list=[]);
                list.Add(value.GetProperty("value").GetDouble());
            }
        }
        return new($"报告 JSON · {id:N} · 仅内嵌值", readings.Select(p => new MeasurementSeries(
            p.Key.Node+"/"+p.Key.Port,p.Key.Node+" · "+p.Key.Port,p.Key.Unit,[..p.Value],token:token)).ToArray(), [..rows]);
    }

    private static IEnumerable<string[]> Csv(TextReader source, CancellationToken token)
    {
        var field = new StringBuilder();
        var columns = new List<string>();
        int rows = 0, size = 0;
        bool quoted = false, closed = false;
        while (true)
        {
            int next = source.Read();
            if (next < 0 && size == 0) yield break;
            if ((size & 8191) == 0) token.ThrowIfCancellationRequested();
            Require(++size <= 2 << 20 && field.Length <= 1 << 20, "CSV 字段或行过长");
            if (quoted)
            {
                Require(next >= 0, "CSV 引号未闭合");
                if (next != '"') field.Append((char)next);
                else if (source.Peek() == '"') { source.Read(); size++; field.Append('"'); }
                else { quoted = false; closed = true; }
                continue;
            }
            if (next is ',' or '\n' or '\r' or -1)
            {
                Require(columns.Count < 256 && Utf8.GetByteCount(field.ToString()) <= 1 << 20);
                columns.Add(field.ToString());
                field.Clear();
                closed = false;
                if (next == ',') continue;
                if (next == '\r' && source.Peek() == '\n') source.Read();
                Require(++rows <= 2000001 && columns.Sum(c => Utf8.GetByteCount(c)) <= 2 << 20);
                yield return [..columns];
                columns.Clear();
                size = 0;
                if (next == -1) yield break;
                continue;
            }
            Require(!closed, "CSV 引号后多余字符");
            if (next == '"') { Require(field.Length == 0); quoted = true; }
            else field.Append((char)next);
        }
    }
}
