using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed record QualityRow(int Id, string Title, string Data, string Note);

public sealed partial class ConsoleViewModel
{
    private QualityAnalysis? _quality;
    private AttemptScope _attemptScope;
    private int _qualityItemIndex, _qualityMode;
    [Observable] private string _qualityItemName = "选择测试项";
    [Observable] private string _qualityScope = "仅首测";
    [Observable] private string _qualityCaption = "在历史记录中查询并载入一条仿真记录，再按相同版本和摘要分析。";
    [Observable] private string _qualityCounts = "";
    [Observable] private string _qualityStats = "";
    [Observable] private string _qualityLegend = "";
    [Observable] private ChartData _qualityPlot = new([]);
    [Observable] private int _qualityRowId;
    public QualityRow[] QualityRows { get; private set; } = [];
    internal QualityResult? QualityResult { get; private set; }

    private void ResetQuality()
    {
        _quality = null;
        _attemptScope = AttemptScope.First;
        _qualityItemIndex = _qualityMode = QualityRowId = 0;
        QualityScope = "仅首测";
        QualityItemName = "选择测试项";
        QualityResult = null;
        QualityPlot = new([]);
        QualityRows = [];
        OnPropertyChanged(nameof(QualityRows));
        QualityCounts = QualityStats = QualityLegend = "";
        QualityCaption = "在历史记录中查询并载入一条仿真记录，再按相同版本和摘要分析。";
    }

    [Command] private void AnalyzeQuality()
    {
        if (ReviewBusy) return;
        if (_reviewStorage is not { } storage || _reviewRun is not { } record)
        {
            QualityCaption = "请先在历史页查询并载入记录。";
            return;
        }
        var plan = PlanIdentity.Of(record.Run);
        ResetQuality();
        QualityCaption = $"正在核验 {plan.Project} v{plan.Version} 的记录…";
        var index = _reviewIndex;
        ReviewOperation(() => QualityAnalysis.ReadAsync(new(storage), index, plan, _reviewStop.Token), analysis =>
        {
            _quality = analysis;
            ReviewSummary = $"查询范围 {_reviewIndex.Rows.Length} 条    /    当前快照仿真 {analysis.First + analysis.Retests} 条";
            RenderQuality();
        });
    }

    [Command] private void NextQualityItem()
    {
        if (_quality?.Items.Length is not > 0) return;
        _qualityItemIndex = (_qualityItemIndex + 1) % _quality.Items.Length;
        RenderQuality();
    }

    [Command] private void NextAttemptScope()
    {
        if (_quality == null) return;
        _attemptScope = (AttemptScope)(((int)_attemptScope + 1) % 3);
        QualityScope = _attemptScope switch { AttemptScope.First => "仅首测", AttemptScope.Retest => "仅复测", _ => "全部尝试" };
        RenderQuality();
    }

    [Command] private void TrendQuality() { _qualityMode = 0; RenderQuality(); }
    [Command] private void HistogramQuality() { _qualityMode = 1; RenderQuality(); }
    [Command] private void ParetoQuality() { _qualityMode = 2; RenderQuality(); }

    [Command] private void InspectQualityPoint()
    {
        if (_qualityMode != 0 || QualityResult?.Samples.ElementAtOrDefault(QualityRowId - 1) is not { } sample)
        {
            ScriptStatus = "请选择趋势中的一条记录。";
            return;
        }
        var row = ReviewRows.FirstOrDefault(r => r.Summary.Key == sample.Run.Key);
        if (row == null) { ScriptStatus = "此记录不在最近 1000 条中，请按序列号缩小范围。"; return; }
        ReviewTab = 0;
        ReviewId = row.Id;
        LoadReview();
    }

    private void RenderQuality()
    {
        if (_quality is not { } data) return;
        var item = data.Items.ElementAtOrDefault(_qualityItemIndex);
        QualityItemName = item?.Label ?? "无可用测试项";
        var result = QualityResult = data.Analyze(item, _attemptScope);
        var stats = result.Stats;
        QualityCaption = $"{data.Identity.Project} v{data.Identity.Version}    首测合格 {data.FirstPassed} / {data.First}" +
            $"    复测 {data.Retests} 次    排除 {data.Excluded} 条    无法查询 {_reviewIndex.Unavailable} 批";
        QualityCounts = $"有效 {stats.ValidCount}    合格 {result.Passed}    超限 {result.Failed}    缺测 {result.Missing}" +
            $"    异常 {result.Abnormal}    无效 {result.Invalid}    证据待复核 {result.Unverified}";
        QualityStats = $"均值 {Display(stats.Mean, result.Unit)}    样本标准差 {Display(stats.SampleStandardDeviation, result.Unit)}" +
            $"    Cpk {(result.Cpk == null ? "—  " + result.Availability : Display(result.Cpk))}";
        QualityRowId = 0;
        var series = new List<ChartSeries>();
        string xUnit;
        if (_qualityMode == 0)
        {
            QualityLegend = "趋势    按时间排列，空缺断线    /    红线上限    ·    橙线下限";
            if (stats.ValidCount > 0)
            {
                void Add(string id, string name, Func<MeasurementResult, double> metric, uint color, SeriesStyle style)
                {
                    var values = result.Samples.Select(p => p.Value == null ? double.NaN : metric(p.Value)).ToArray();
                    series.Add(new(id, name, new SampledData(values, 1), result.Unit, style, Color.FromRgb(color)));
                }
                Add("high", "上限", x => x.High, 0xB62E4C, SeriesStyle.Line);
                Add("low", "下限", x => x.Low, 0xC16C14, SeriesStyle.Line);
                Add("value", "测量", x => x.Value, 0x0969BD, SeriesStyle.LineAndScatter);
            }
            QualityRows = result.Samples.Select((point, i) => new QualityRow(i + 1,
                $"{i + 1}  {point.Run.Serial}", Display(point.Value?.Value), (point.Retest ? "复测 " : "首测 ") + point.Note)).ToArray();
            xUnit = "序号";
        }
        else if (_qualityMode == 1)
        {
            QualityLegend = "分布    按有效样本等宽分组，末组含上界";
            var bins = result.Distribution;
            if (bins.Length > 0) series.Add(new("histogram", "频数",
                new SampledData(bins.Select(b => (double)b.Count).ToArray(), 1), "次", SeriesStyle.Bar, Color.FromRgb(0x087F83)));
            QualityRows = bins.Select((bin, i) => new QualityRow(i + 1, $"{i + 1}  [{bin.Lower:G5}, {bin.Upper:G5}{(i == bins.Length - 1 ? "]" : ")")}",
                $"{bin.Count}", $"{bin.Count * 100d / stats.ValidCount:F1}%")).ToArray();
            xUnit = "组号";
        }
        else
        {
            QualityLegend = "Pareto    全部测试项超限次数与异常，右表列出累计占比";
            var causes = result.Pareto;
            if (causes.Length > 0) series.Add(new("pareto", "次数",
                new SampledData(causes.Select(b => (double)b.Count).ToArray(), 1), "次", SeriesStyle.Bar, Color.FromRgb(0xB34423)));
            QualityRows = causes.Select((cause, i) => new QualityRow(i + 1,
                $"{i + 1}  {cause.Name}", $"{cause.Count}", $"{cause.CumulativePercent:F1}%")).ToArray();
            xUnit = "排名";
        }
        if (series.Count == 0) QualityLegend += "    ·    无数据";
        OnPropertyChanged(nameof(QualityRows));
        try { QualityPlot = new(series, xUnit); }
        catch (ArgumentException e) { QualityPlot = new([]); ScriptStatus = e.Message; }
    }
}
