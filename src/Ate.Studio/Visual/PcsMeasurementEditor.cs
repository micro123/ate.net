using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    private string _measureCode = "";
    private string _measureLocation = "";

    private void PcsMeasurementEditor(PcsPlan plan, PcsItem item, Panel list, Panel props)
    {
        // Titles, units, ranges and available choices come from the frozen form. Draft feedback is local only.
        var specs = InspectionSectionFor(item.Number) is { } section
            ? section.Forms.Select(f => new PcsMeasureSpec(f.Key,item.Number,f.Title,f.Hint,
                f.Fields.Select(p => new PcsMeasureField(p.Title,p.Unit,p.Minimum,p.Maximum,p.Integer,p.Parameter,p.Choices)).ToArray(),
                PcsPlan.Measures[f.Key].Evaluate)).ToArray()
            : PcsPlan.Measures.Values.Where(s => s.Item == item.Number).ToArray();
        void Evidence() => Guard(() => ShowPcs("检查证据"));
        if (specs.Length == 0)
        {
            list.Add(Hint("此项目使用采集记录或检查单。专项读数支持防护等级和第 37–55 项。"),
                Row("查看检查证据",Evidence),Row("查看工况表",() => Guard(() => ShowPcs("工况表"))));
            return;
        }
        void SelectMeasurement(string code, string location = "")
        {
            _measureCode = code;
            _measureLocation = location;
            ShowPcs("专项读数");
        }
        var rows = plan.MeasurementsFor(item.Number).ToArray();
        var current = rows.FirstOrDefault(r => r.Code == _measureCode && r.Location == _measureLocation);
        var spec = specs.FirstOrDefault(s => s.Code == _measureCode) ?? specs[0];
        var choice = Options(props,"读数类型",specs.Select(s => s.Label).ToArray(),spec.Label);
        ChangePcsSelection(choice,i => SelectMeasurement(specs[i].Code));
        var location = Field(props,"测点名称",current?.Location ?? "");
        var reference = Field(props,"专项报告编号",current?.Reference ?? "");
        list.Add(Hint($"GB/T 34120—2023 §{item.Requirement}    ·    {spec.Hint}"),
            Section($"{(current == null ? "新增" : "编辑")}测点    ·    {spec.Label}"));
        var inputs = new List<Func<double>>();
        var controls = new List<Control>();
        foreach (var (field,i) in spec.Fields.Select((f,i) => (f,i)))
        {
            controls.Add(PcsCell(field.Label));
            if (field.Choices is { } options)
            {
                var selector = PcsChoice(["请选择",..options],current == null ? "" : options[(int)current.Values[i]]);
                inputs.Add(() => selector.SelectedIndex <= 0
                    ? throw new InvalidDataException("请选择" + field.Name) : selector.SelectedIndex-1);
                controls.Add(selector);
            }
            else
            {
                var input = new TextBox { Text = current == null ? "" : N(current.Values[i]), Height = 32 };
                inputs.Add(() => string.IsNullOrWhiteSpace(input.Text)
                    ? throw new InvalidDataException("请填写" + field.Label) : Number(input));
                controls.Add(input);
            }
        }
        foreach (var line in controls.Chunk(4)) list.Add(PcsLine("1.15*,*,1.15*,*",line));
        PcsMeasurement Read() => new(spec.Code,location.Text.Trim(),reference.Text.Trim(),inputs.Select(read => read()).ToArray());
        var preview = new Border { Visible = false };
        void Preview(PcsMeasurement entry, bool draft)
        {
            entry.Validate();
            var results = spec.Evaluate(plan,entry.Values);
            const string cols = "1.4*,1.1*,2.7*,.8*";
            var panel = new Panel();
            panel.Add(PcsBand(SpecLine(cols,[draft ? "预览 · 未保存" : "已存结果","读数","核对依据","状态"])));
            foreach (var r in results)
            {
                uint color = r.Verdict switch
                {
                    TestVerdict.Fail => 0xB12230, TestVerdict.Indeterminate => 0x975000,
                    TestVerdict.Pass => 0x00694C, _ => 0x45627B
                };
                var line = PcsLine(cols,PcsCell(r.Name),PcsCell(r.Reading),PcsCell(r.Rule),PcsCell(r.Status,color));
                line.Height = 25;
                panel.Add(line);
            }
            preview.Child = panel;
            preview.Visible = true;
        }
        if (current != null) Preview(current,false);
        foreach (var box in controls.OfType<TextBox>().Append(location).Append(reference))
            box.Observe(TextBox.TextProperty,_ => preview.Visible = false);
        foreach (var box in controls.OfType<ComboBox>())
            box.SelectionChanged += (_,_) => preview.Visible = false;
        list.Add(preview);
        void Save(PcsMeasurement? value, bool copy = false)
        {
            var next = (plan.Measurements ?? []).ToList();
            if (current != null && !copy)
            {
                if (value == null) next.Remove(current); else next[next.IndexOf(current)] = value;
            }
            else if (value != null) next.Add(value);
            var changed = plan with { Measurements = next.Count == 0 ? null : next.ToArray() };
            changed.Validate();
            _measureCode = spec.Code;
            _measureLocation = value?.Location ?? "";
            Edit(Project with { Pcs = changed });
            Status = value == null ? "已移除测点" : "已保存专项读数，请在检查证据中复核原报告";
        }
        props.Add(Key("预览核对结果", () => Guard(() => Preview(Read(),true))),
            Key(current == null ? "添加测点" : "保存测点", () => Guard(() => Save(Read()))));
        if (current != null)
            props.Add(Row("改名后另存为新测点", () => Guard(() => Save(Read(),true))),
                Row("新建空白测点", () => Guard(() => SelectMeasurement(spec.Code))),
                Row("移除测点", () => Guard(() => Save(null))));
        props.Add(Row("查看检查证据",Evidence), Hint("读数随工程保存。审核结论另填，数值超限不能由人工勾选覆盖。"));
        list.Add(Section($"本项测点    {rows.Length} 组    ·    点击测点编辑"));
        const int size = 8;
        int page = current == null ? 0 : Array.IndexOf(rows,current) / size;
        if (rows.Length > size)
        {
            var pages = rows.Chunk(size).Select((chunk,i) => $"第 {i+1} 页    {chunk[0].Location}").ToArray();
            var jump = PcsChoice(pages,pages[page]);
            ChangePcsSelection(jump,i => SelectMeasurement(rows[i*size].Code,rows[i*size].Location));
            list.Add(jump);
        }
        const string columns = "1.4*,1.6*,1.4*,0.8*";
        list.Add(PcsBand(SpecLine(columns, ["测点","类型","报告编号","读数核对"])));
        foreach (var row in rows.Skip(page*size).Take(size))
        {
            var select = Row(row.Location,() => Guard(() => SelectMeasurement(row.Code,row.Location)),row == current);
            select.ToolTipText = row.Location;
            var checkedRows = row.Read(plan);
            var status = checkedRows.All(r => r.Verdict == TestVerdict.NotEvaluated) ? PcsCell("仅记录") :
                PcsFinding.Overall(checkedRows) switch
                {
                    TestVerdict.Pass => PcsCell("符合",0x00694C),
                    TestVerdict.Fail => PcsCell("超限",0xBA2735),
                    _ => PcsCell("待复核",0x995100)
                };
            list.Add(PcsLine(columns,select,PcsCell(row.Spec.Label),PcsCell(row.Reference),status));
        }
    }
}
