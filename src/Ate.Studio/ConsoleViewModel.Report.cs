using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed record ReportBinding(int Id, string Title, string State);

public sealed partial class ConsoleViewModel
{
    private RunKey? _reviewKey;
    private ReportField[] _reportFields = ReportTemplate.Default.Fields;
    private int _reportPage;
    private bool _loadingReport;
    internal Func<bool, string?>? ChooseTemplatePath { get; set; }
    internal Func<string, string?>? ChooseReportPath { get; set; }
    internal HistoryReport? ReportPreview { get; private set; }
    public ReportBinding[] ReportBindings { get; private set; } = [];
    public ReportLine[] ReportLines { get; private set; } = [];
    [Observable] private string _reportTitle = ReportTemplate.Default.Title;
    [Observable] private string _reportSize = "8";
    [Observable] private string _reportDigits = "";
    [Observable] private int _reportRow;
    [Observable] private int _reportSelection = 1;
    [Observable] private string _reportMessage = "先在历史记录页查询并载入记录。";
    [Observable] private string _reportHeading = "";
    [Observable] private string _reportDetails = "";
    [Observable] private string _reportNumber = "";
    [Observable] private string _reportReference = "";

    private void RefreshBindings(int index)
    {
        ReportBindings = _reportFields.Select((f, i) => new ReportBinding(i + 1, ReportTemplate.Labels[f.Key],
            f.Visible ? "显示" : "隐藏")).ToArray();
        OnPropertyChanged(nameof(ReportBindings));
        ReportSelection = index + 1;
        BuildPreview();
    }

    private void ChangeBinding(int offset)
    {
        int from = ReportSelection - 1, to = from + offset;
        if (from < 0 || from >= _reportFields.Length || to < 0 || to >= _reportFields.Length) return;
        if (from == to) _reportFields[from] = _reportFields[from] with { Visible = !_reportFields[from].Visible };
        else (_reportFields[from], _reportFields[to]) = (_reportFields[to], _reportFields[from]);
        RefreshBindings(to);
    }

    private void SelectReportRow()
    {
        if (ReportLines.FirstOrDefault(x => x.Id == ReportRow) is { } row)
            ReportMessage = $"{row.Id}    {row.Name}    {row.Raw} {row.Unit}    {row.Limits}    {row.Verdict}";
    }

    [Command] private void ShowReportReference() => ReportMessage = ReportReference;
    [Command] private void ToggleReportField() => ChangeBinding(0);
    [Command] private void MoveReportUp() => ChangeBinding(-1);
    [Command] private void MoveReportDown() => ChangeBinding(1);
    [Command] private void NextReportPage() => ShowReportPage(_reportPage + 1);
    [Command] private void PreviousReportPage() => ShowReportPage(_reportPage - 1);

    private ReportTemplate CurrentTemplate()
    {
        if (!int.TryParse(ReportSize, out int size)) throw new InvalidDataException("每页项数应为 1 至 16。");
        int digits = 0;
        if (ReportDigits != "" && !int.TryParse(ReportDigits, out digits)) throw new InvalidDataException("小数位数应为 0 至 9，留空显示原值。");
        return new ReportTemplate(1, ReportTitle, size, ReportDigits == "" ? null : digits, [.. _reportFields]).Validate();
    }

    private void BuildPreview()
    {
        if (_loadingReport) return;
        ReportPreview = null;
        ReportHeading = ReportDetails = ReportNumber = ReportReference = "";
        ReportLines = [];
        try
        {
            var template = CurrentTemplate();
            if (_reviewRun == null || _reviewKey == null) ReportMessage = "先在历史记录页查询并载入记录。";
            else
            {
                ReportPreview = HistoryReport.Build(template, _reviewKey, _reviewRun);
                ReportHeading = $"{ReportPreview.Title}    /    仅仿真    /    {ReportPreview.Result}";
                ReportDetails = ReportPreview.Identity + "\n" + string.Join("\n", ReportPreview.Headers.Chunk(2).Select(pair =>
                    string.Join("     ", pair.Select(h => $"{h.Name}  {h.Value}"))));
                ReportReference = ReportPreview.Reference;
                ReportMessage = ReportPreview.Precision;
                ShowReportPage(0);
                return;
            }
        }
        catch (Exception e) { ReportMessage = e.Message; }
        OnPropertyChanged(nameof(ReportLines));
    }

    private void ShowReportPage(int page)
    {
        if (ReportPreview is not { } preview) return;
        _reportPage = Math.Clamp(page, 0, preview.Pages.Length - 1);
        ReportRow = 0;
        ReportLines = preview.Pages[_reportPage];
        ReportMessage = preview.Precision;
        ReportNumber = $"第 {_reportPage + 1} / {preview.Pages.Length} 页";
        if (ReportLines.Length == 0) ReportMessage = "无测量结果";
        OnPropertyChanged(nameof(ReportLines));
    }

    [Command] private void SaveTemplate()
    {
        try
        {
            var template = CurrentTemplate();
            if (ChooseTemplatePath?.Invoke(true) is not { } path) return;
            template.Save(path);
            ReportMessage = $"模板已保存    {Path.GetFileName(path)}";
        }
        catch (Exception e) { ReportMessage = e.Message; }
    }

    [Command] private void OpenTemplate()
    {
        try
        {
            if (ChooseTemplatePath?.Invoke(false) is not { } path) return;
            var template = ReportTemplate.Open(path);
            _loadingReport = true;
            try
            {
                ReportTitle = template.Title;
                ReportSize = template.PageSize.ToString();
                ReportDigits = template.Decimals?.ToString() ?? "";
                _reportFields = template.Fields;
            }
            finally { _loadingReport = false; }
            RefreshBindings(0);
        }
        catch (Exception e) { ReportMessage = "无法载入模板。 " + e.Message; }
    }

    [Command] private void ExportReport()
    {
        if (ReviewBusy) return;
        if (_reviewKey is not { } key || ReportPreview is not { } preview || _reviewStorage is not { } storage)
        {
            BuildPreview();
            return;
        }
        try
        {
            var template = CurrentTemplate();
            if (ChooseReportPath?.Invoke($"simulation-{key.Run:N}.html") is not { } path) return;
            ReportMessage = "正在核验原始记录…";
            var summary = ReviewSummary;
            ReviewOperation(async () =>
            {
                await preview.ExportAsync(storage, key, template, path);
                return Path.GetFileName(path);
            }, file =>
            {
                ReviewSummary = summary;
                ReportMessage = $"已导出    {file}";
            }, error => ReportMessage = "无法导出。 " + error);
        }
        catch (Exception e) { ReportMessage = e.Message; }
    }
}
