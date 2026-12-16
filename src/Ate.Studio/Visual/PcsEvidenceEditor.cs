using System.Globalization;
using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string?,string?>? ChooseEvidence;
    private string? _checkId;

    private void PcsEvidenceEditor(PcsPlan plan, PcsItem item, Panel list, Panel props)
    {
        var checks = InspectionSectionFor(item.Number) is { } section
            ? section.Checks.Select(c => new PcsCheck(c.Key,item.Number,c.Prompt,section.Method,section.Requirement)).ToArray()
            : PcsCheck.For(item.Number);
        var current = checks.FirstOrDefault(c => c.Id == _checkId) ?? checks[0];
        string scope = plan.ReviewScope(item.Number);
        var saved = plan.Evidence.FirstOrDefault(e => e.CheckId == current.Id);
        var file = saved?.Attachment;
        list.Add(Hint($"GB/T 34120—2023 §{item.Requirement}    ·    {checks.Length} 个子项    ·    选择编号填写或复核"));
        if (HasMeasurementForms(item.Number))
            list.Add(Row($"专项读数    已录 {plan.MeasurementsFor(item.Number).Count()} 个测点",() => Guard(() => ShowPcs("专项读数"))));
        const string columns = "94,2.7*,1.2*,*,*";
        list.Add(PcsBand(SpecLine(columns, ["编号", "检查内容", "材料", "检查人", "状态"])));
        foreach (var check in checks)
        {
            var entry = plan.Evidence.FirstOrDefault(e => e.CheckId == check.Id);
            string state = entry == null ? "待填" : !entry.Applies(scope) ? "已变更" :
                entry.Decision == PcsDecision.Fail ? "不符合" : string.IsNullOrWhiteSpace(entry.Reviewer) ? "待复核" : entry.Label;
            var select = Row(check.Id, () => Guard(() => { _checkId = check.Id; ShowPcs("检查证据"); }), check == current);
            var row = PcsLine(columns, select, PcsCell(check.Prompt), PcsCell(entry?.Attachment?.Name ?? entry?.Reference ?? "—"),
                PcsCell(entry?.Inspector ?? "—"), PcsCell(state, state switch { "符合" => 0x00694C, "不符合" => 0xBA2735, _ => 0x995100 }));
            if (current == check) list.Add(PcsBand(row)); else list.Add(row);
        }
        list.Add(Section(current.Id), Hint(current.Prompt));
        if (saved != null && !saved.Applies(scope)) list.Add(Hint("依据已改变。核对后重新保存，原结论不会自动沿用。"));
        var observation = Field(list, "实际观测 / 不适用原因", saved?.Observation ?? "");
        var reference = Field(list, "材料编号或相关试验记录号", saved?.Reference ?? "");
        var fileLabel = Hint("");
        var hash = PcsCell("");
        void FileInfo()
        {
            fileLabel.Text = file == null ? "可附加一份图像、表格、文本或 PDF，单件不超过 8 MB。" : $"{file.Name}    {file.Content.Length:N0} 字节    SHA-256";
            hash.Text = hash.ToolTipText = file?.Hash ?? "";
            hash.Visible = file != null;
        }
        FileInfo();
        list.Add(fileLabel, hash, PcsLine("*,*,*",
            Row("选择附件", () => Guard(() =>
            {
                if (ChooseEvidence?.Invoke(null) is not { } path) return;
                file = PcsAttachment.Read(path);
                FileInfo();
            })), Row("清除附件", () => Guard(() => { file = null; FileInfo(); })), Row("导出附件", () => Guard(() =>
            {
                if (file == null) throw new InvalidDataException("请先选择附件");
                if (ChooseEvidence?.Invoke(file.Name) is not { } path) return;
                file.Export(path);
                Status = "已保存附件副本";
            }))));
        string[] states = ["待复核", "符合", "不符合", "不适用"];
        var decision = Options(props, "检查结果", states, saved?.Label ?? states[0]);
        var inspector = Field(props, "检查人", saved?.Inspector ?? plan.Session.Inspector);
        var reviewer = Field(props, "复核人", saved?.Reviewer ?? "");
        var date = Field(props, "检查日期 (yyyy-MM-dd)", (saved?.Date ?? plan.Session.Date)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "");
        var reading = Field(props, "实测值（选填）", OptionalValue(saved?.Reading));
        var unit = Field(props, "单位", saved?.Unit ?? "");
        void Change(PcsEvidence? next)
        {
            var records = plan.Evidence.Where(e => e.CheckId != current.Id).ToList();
            if (next != null) records.Add(next);
            Edit(Project with { Pcs = plan with { Evidence = records.ToArray() } });
        }
        props.Add(Key("保存检查记录", () => Guard(() => Change(new(current.Id, (PcsDecision)decision.SelectedIndex,
            observation.Text.Trim(), reference.Text.Trim(), inspector.Text.Trim(), reviewer.Text.Trim(), ReadDate(date), scope)
            { Attachment = file, Reading = OptionalNumber(reading), Unit = unit.Text.Trim() }))),
            Hint("附件和输入将在保存后写入工程。未填复核人时，符合结论保留待复核。"));
        if (saved != null) props.Add(Row("移除检查记录", () => Guard(() => Change(null))));
    }
}
