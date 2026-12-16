using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private HistoryReport? _preview;

    private void ReportEditor(Panel tools, ScrollViewer board, Panel props)
    {
        var template = Project.Template ?? ReportTemplate.Default;
        void Apply(ReportTemplate next) => Edit(Project with { Template = next.Validate() });
        tools.Add(Section("单击切换页眉字段"));
        foreach (var f in template.Fields)
            tools.Add(Row((f.Visible ? "✓  " : "    ") + ReportTemplate.Labels[f.Key], () => Guard(() =>
                Apply(template with { Fields = template.Fields.Select(x => x == f ? x with { Visible = !x.Visible } : x).ToArray() })), f.Visible));
        var title = Field(props, "报告标题", template.Title);
        var size = Field(props, "每页测量数", template.PageSize.ToString());
        var digits = Field(props, "小数位（留空显示原值）", template.Decimals?.ToString() ?? "");
        props.Add(Key("应用模板", () => Guard(() => Apply(template with { Title = title.Text,
            PageSize = int.Parse(size.Text), Decimals = digits.Text == "" ? null : int.Parse(digits.Text) }))));
        var list = new Panel { Padding = new(18), Spacing = 8 };
        board.Content = list;
        list.Add(new TextBlock { Text = template.Title, FontSize = 20, Wrap = true });
        if (_preview == null)
        {
            list.Add(Section(string.Join("    ", template.Fields.Where(f => f.Visible).Select(f => ReportTemplate.Labels[f.Key]))),
                Section("测试项    /    测量值    /    单位    /    限值    /    判定"),
                Section("应用模板后运行仿真，可在此预览已核验的测量结果。"));
            return;
        }
        list.Add(Section(_preview.Identity + "    " + _preview.Result));
        foreach (var header in _preview.Headers) list.Add(Section(header.Name + "    " + header.Value));
        int page = 0;
        foreach (var rows in _preview.Pages)
        {
            list.Add(Section($"第 {++page} / {_preview.Pages.Length} 页    合格 {rows.Count(x => x.Verdict == "合格")} / {rows.Length}"));
            foreach (var line in rows)
                list.Add(new TextBlock { Text = $"{line.Id}    {line.Name}    {line.Value} {line.Unit}    {line.Limits}    {line.Verdict}", Wrap = true });
        }
    }
}
