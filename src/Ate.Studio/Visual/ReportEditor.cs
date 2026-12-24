using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private HistoryReport? _preview;
    internal Func<string?>? ChoosePreviewPath;

    private void ReportEditor(Panel tools, ScrollViewer board, Panel props)
    {
        var template = Project.Template ?? (Project.HasInspectionPlan ? PcsPlan.StandardReport : ReportTemplate.Default);
        void Apply(ReportTemplate next) => Edit(Project with { Template = next.Validate() });
        void Arrange(ReportField[] set, IReadOnlyDictionary<string,string> labels, Func<ReportField[],ReportTemplate> change)
        {
            var fields = new Dictionary<Button, ReportField>();
            foreach (var f in set)
            {
                var button = Row((f.Visible ? "✓  " : "    ") + labels[f.Key], () => Guard(() =>
                    Apply(change(set.Select(x => x == f ? x with { Visible = !x.Visible } : x).ToArray()))), f.Visible);
                button.PointerUp += (_, e) =>
                {
                    if (!button.IsPressed) return;
                    var dest = fields.FirstOrDefault(pair => pair.Key.WindowBounds.Contains(e.WindowPosition)).Value;
                    if (dest == null || dest == f) return;
                    var order = set.ToList();
                    int index = order.IndexOf(dest);
                    order.Remove(f);
                    order.Insert(index, f);
                    Guard(() => Apply(change([..order])));
                };
                fields[button] = f;
                tools.Add(button);
            }
        }
        tools.Add(Section("单击显示或隐藏，拖动排序"));
        if (Project.HasInspectionPlan)
        {
            Arrange(template.PcsSections ?? PcsReport.DefaultSections(), PcsReport.Sections,
                sections => template with { PcsSections = sections });
            tools.Add(Section("页眉字段"));
        }
        Arrange(template.Fields, ReportTemplate.Labels, fields => template with { Fields = fields });
        var title = Field(props, "报告标题", template.Title);
        var size = Field(props, "每页测量数", template.PageSize.ToString());
        var digits = Field(props, "小数位（留空显示原值）", template.Decimals?.ToString() ?? "");
        var footer = Field(props, "页脚", template.Footer ?? "");
        var summary = Options(props, "合格比例图", ["显示", "隐藏"], template.HideSummary ? "隐藏" : "显示");
        ComboBox? range = null, channel = null;
        if (Project.HasInspectionPlan)
        {
            var plots = template.Plots ?? new();
            range = Options(props, "曲线范围", ["每项首组", "全部工况"], plots.AllCases ? "全部工况" : "每项首组");
            channel = Options(props, "绘图通道", ["全部通道", ..PcsCapture.Channels.Keys], plots.Channel);
        }
        props.Add(Key("应用模板", () => Guard(() => Apply(template with { Title = title.Text,
            Plots = range == null ? null : new(range.SelectedIndex == 1, channel!.SelectedIndex == 0 ? "" : (string)channel.SelectedItem!),
            PageSize = int.Parse(size.Text), Decimals = digits.Text == "" ? null : int.Parse(digits.Text),
            Footer = footer.Text.Trim() is { Length: > 0 } text ? text : null, HideSummary = summary.SelectedIndex == 1 }))));
        var list = new Panel { Padding = new(18), Spacing = 8 };
        board.Content = list;
        list.Add(new TextBlock { Text = template.Title, FontSize = 20, Wrap = true });
        if (_preview is not { } report)
        {
            list.Add(Section(string.Join("    ", template.Fields.Where(f => f.Visible).Select(f => ReportTemplate.Labels[f.Key]))),
                ReportRow("序", "测试项", "测量值", "单位", "限值", "判定"),
                Section(!Project.HasInspectionPlan ? "应用模板并完成测试后，可逐页预览核验后的结果。" : "应用模板后点击复算，查看条款总览和记录曲线。"));
            if (Project.HasInspectionPlan)
            {
                var sections = (template.PcsSections ?? PcsReport.DefaultSections())
                    .Where(f => f.Visible).Select(f => new TimelineEntry(PcsReport.Sections[f.Key]));
                list.Add(new StudioTimeline { Entries = [new("条款总览"), ..sections, new("复算明细")] });
            }
            if (template.Footer != null) list.Add(Section(template.Footer));
            return;
        }
        props.Add(Key("导出打印版 HTML", () => Guard(() =>
        {
            if (ChoosePreviewPath?.Invoke() is not { } path) return;
            if (!path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) path += ".html";
            if (report.Pcs != null) { ExportPcsReport(_storage,report,template,path); return; }
            ReportTemplate.WriteNew(path, System.Text.Encoding.UTF8.GetBytes(report.Html()));
            Status = "已导出打印版    " + path;
        })));
        void Show(int page)
        {
            var rows = report.Pages[page];
            var paper = new Panel { Padding = new(18), Spacing = 6 };
            var controls = new Grid { ColumnSpec = "96,*,96", Height = 34 };
            var previous = Key("上一页", () => Show(page - 1));
            var next = Key("下一页", () => Show(page + 1));
            previous.IsEnabled = page > 0;
            next.IsEnabled = page + 1 < report.Pages.Length;
            var label = Section($"打印预览    第 {page + 1} / {report.Pages.Length} 页");
            Grid.SetColumn(label, 1);
            Grid.SetColumn(next, 2);
            controls.Add(previous, label, next);
            paper.Add(controls, new TextBlock { Text = report.Title, FontSize = 20, Wrap = true },
                Section(report.Source + "    " + report.Identity + "    " + report.Result));
            if (report.Pcs != null)
                paper.Add(Row("返回条款总览", () => PcsOverview(board, report, Show)));
            foreach (var header in report.Headers) paper.Add(Section(header.Name + "    " + header.Value));
            paper.Add(ReportRow("序", "测试项", "测量值", "单位", "限值", "判定"));
            foreach (var line in rows)
                paper.Add(ReportRow(line.Id.ToString(), line.Name, line.Value, line.Unit, line.Limits, line.Verdict));
            if (rows.Length == 0) paper.Add(Section("无测量结果"));
            else if (!report.HideSummary && HistoryReport.Summary(rows) is { Passed: var passed, Judged: > 0 and var judged })
            {
                var ratio = new Grid { Height = 12 };
                ratio.ColumnSpec = (passed == 0 ? "0" : passed + "*") + "," +
                    (passed == judged ? "0" : (judged - passed) + "*");
                var fail = new Border { BackgroundColor = Color.FromRgb(0xC44233) };
                Grid.SetColumn(fail, 1);
                ratio.Add(new Border { BackgroundColor = Color.FromRgb(0x087B62) }, fail);
                paper.Add(Section($"本页合格   {passed} / {judged}"), ratio);
            }
            if (page + 1 == report.Pages.Length)
                foreach (var shot in report.PanelImages)
                    paper.Add(Section(shot.Title + " · " + shot.Control), CaptureImage(shot, compact: false));
            if (report.Footer != null) paper.Add(Section(report.Footer));
            paper.Add(Section(report.Precision), Section(report.Reference));
            board.Content = paper;
            board.VerticalOffset = 0;
        }
        if (report.Pcs != null) PcsOverview(board, report, Show);
        else Show(0);
    }

    private static Grid ReportRow(params string[] values)
    {
        var row = new Grid { ColumnSpec = "38,1.3*,*,60,1.35*,62", Height = 32 };
        for (int i = 0; i < values.Length; i++)
        {
            var cell = new TextBlock { Text = values[i], Wrap = false, ScrollOnOverflow = true,
                VerticalAlignment = Alignment.Center, Margin = new(6, 0),
                Foreground = Color.FromRgb(values[^1] == "超限" ? 0xB3271Cu : 0x253950u) };
            Grid.SetColumn(cell, i);
            row.Add(cell);
        }
        return row;
    }
}
