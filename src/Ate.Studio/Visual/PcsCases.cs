using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    private bool _showFindings;
    private int _findingsPage;
    private bool ShowingInspectionResults => Page == "检测方案" && Project.Inspections != null &&
        _pcsPage == "工况表" && _showFindings;


    private void RideFields(PcsPlan plan, Panel props)
    {
        props.Add(Section("穿越试验参数"));
        var fault = Options(props, "不对称故障", PcsPlan.UnbalancedFaults, plan.UnbalancedFault);
        var gap = Field(props, "两次跌落间隔 (ms)", N(plan.FaultGapMs));
        var limit = Field(props, "无功输出能力 (% In)", N(plan.IqCapacityPercent));
        var lower = Field(props, "高穿最低直流电压 (V)，0 取下限", N(plan.HighRideDcV));
        props.Add(Key("应用穿越参数", () => Guard(() =>
        {
            var next = plan with { UnbalancedFault = (string)fault.SelectedItem!, FaultGapMs = int.Parse(gap.Text),
                IqCapacityPercent = Number(limit), HighRideDcV = Number(lower) };
            Edit(Project with { Pcs = plan.UpdatePresets(next) });
        })), Hint("更改前请核对已有工况。预设均对应 1 ms 步进的 20 ms 滑窗仪表数据。"));
    }

    private void RegulationFields(PcsPlan plan, Panel list)
    {
        var r = plan.Regulation;
        list.Add(Section("一次调频与惯量响应共用参数"));
        TextBox Input(double value) => new() { Text = N(value), Height = 32 };
        var low = Input(r.LowPercent);
        var high = Input(r.HighPercent);
        var droop = Input(r.DroopPercent);
        var dead = Input(r.DeadbandHz);
        var limit = Input(r.LimitPercent);
        var inertia = Input(r.InertiaSeconds);
        var window = Input(r.RateWindowMs);
        const string columns = "1.5*,*,1.5*,*";
        list.Add(PcsLine(columns, PcsCell("低功率 %"), low, PcsCell("高功率 %"), high),
            PcsLine(columns, PcsCell("死区 ±Hz"), dead, PcsCell("调差率 %"), droop),
            PcsLine(columns, PcsCell("惯性常数 s"), inertia, PcsCell("限幅 % Pn"), limit),
            PcsLine(columns, PcsCell("变化率窗口 ms"), window, Key("更新参数", () => Guard(() =>
            {
                var changed = new PcsRegulation(Number(low), Number(high), Number(droop), Number(dead), Number(limit),
                    Number(inertia), int.Parse(window.Text));
                var next = plan with { Regulation = changed };
                if (plan.Cases.Any(c => c.Item is 12 or 13 && c.Capture != null && changed != r))
                    throw new InvalidDataException("请先移除一次调频和惯量响应的已存记录");
                Edit(Project with { Pcs = plan.UpdatePresets(next) });
            }))),
            Hint("功率 10–30% 和 70–100%，调差率 0.5–3%，限幅至少 20%。试验共同范围取死区 0.03–0.05 Hz、惯性常数 4–12 s、窗口 100–200 ms。"));
    }

    private void SetCase(PcsPlan plan, PcsCase? old, PcsCase? value)
    {
        var cases = plan.Cases.ToList();
        if (old == null) cases.Add(value!);
        else if (value == null) cases.Remove(old);
        else cases[cases.IndexOf(old)] = value;
        _caseId = value?.Id ?? "";
        Edit(Project with { Pcs = plan with { Cases = [..cases] } });
    }

    private void PcsCases(PcsPlan plan, PcsItem item, PcsCase[] cases, PcsCase? current, Panel tools, Panel list, Panel props)
    {
        var preset = plan.Preset(item.Number);
        if (preset.Length != 0)
        {
            tools.Add(Row("补齐标准工况", () => Guard(() => Edit(Project with { Pcs = plan.AddPreset(item.Number) }))),
                Row("仿真缺失工况", () => Guard(() => SimulatePcsCases(plan,[item.Number]))));
        }
        tools.Add(Row("＋  自定义工况", () => Guard(() =>
        {
            var sample = preset.FirstOrDefault(c => c.Ordinal) ?? new PcsCase("", item.Number, "自定义", plan.DcPoints[1], 100, 10000, 20, []);
            SetCase(plan, null, sample with { Id = PcsPlan.FreeId("case" + item.Number, plan.Cases), Mode = "自定义" });
        })));
        list.Add(Hint($"记录 {cases.Count(c => c.Capture != null)} / {cases.Length} 组    " +
            (preset.Length == 0 ? "自定义记录" : $"预设 {preset.Length} 组") + "    选择编号查看参数。仿真仅填充空白预设。"));
        string? note = item.Number switch
        {
            4 => "Fault 为外部故障标记，Trip 为异常或保护，Run 为运行。1 有效，0 无效。Alarm 非零为报警码。动作值取首次异常时刻。",
            5 => "Riso 实测绝缘电阻，Rlimit 实际保护值，单位 kΩ。正负极分别记录。Alarm 为报警码，Run 为运行状态。",
            6 => "CmdRun 与 Run 分别是启停指令和回读。Pset 与 Pac 为功率指令和实际功率，核对 20% Pn。这里只分析记录。",
            7 => "核对 30% Pn 遥测记录。Battery 为电池状态，BmsLink 和 MonitorLink 为通信状态。状态含义需人工复核。",
            8 => "FaultCount 为故障统计，Echarge 和 Edischarge 分别为充、放电量查询结果，单位 kWh。",
            9 => "EventCount 为事件数。StoredDays 填已核实的本地存储能力天数，请勿填开机天数。记录窗口可按来源修改。",
            10 => "负值充电，正值放电。核对无功方向，按图 11 感性为正、容性为负，图 2 实线以外仅记录。",
            20 => "每个 10 min 工况导入总量与各次电流。Order 为 0 表示总量，其余为谐波次数，Iharm 单位 A。",
            21 or 23 => "可导入仪表输出的 10 min 汇总值，或更改周期导入等间隔指标序列。相位偏差单位为度。",
            24 => "导入 3 s 周期的负序电压不平衡度，10 min 共 200 点。P95 采用升序第 190 点。",
            25 => "Pst 每 10 min 一行。连续分档 12 行，额定档占最后 3 行。启停前后各 5 min，共 24 行。",
            27 or 28 or 29 => "按图示轮廓预设。先导入空载电压曲线，与同来源负载记录配对。负值充电，正值放电。",
            33 => "P、Q 为相对负载标称值的偏差百分数。表 7 共 31 组，导入后点击“补齐标准工况”可按已测时间追加扩展点。",
            57 => "F 为间谐波频率，InterV 和 FundV 分别为间谐波与基波电压有效值。每个频点一行。",
            34 => "充电   Pdc ÷ (Pac + Paux)      放电   Pac ÷ (Pdc + Paux)      先求均值，各取三组最大值。",
            35 => "(Pdc + Pac + Paux) ÷ Pn   流入为正。待机取三组最大值，空载合取六组最大值。",
            18 or 19 => "导入仪表测得的交流分量有效值。各工况取最大值，分别以最大直流电流、电压归一化。",
            36 => "1 m，A 计权。按前、右、后、左填写实测与背景声级。四行按位置编号 0 至 3 排列。",
            _ => item.Qualification(plan)
        };
        if (note != null) list.Add(Hint(note));
        if (item.Number is 12 or 13) RegulationFields(plan, list);
        if (cases.Length == 0)
        {
            if (item.Number is 27 or 28 or 29) RideFields(plan, props);
            list.Add(Hint(preset.Length != 0 ? "点击左侧“补齐标准工况”，再导入采集记录或生成仿真数据。"
                : "可新增自定义工况，或提供本项检查记录。"));
            if (HasMeasurementForms(item.Number))
                list.Add(Row("录入专项报告读数",() => Guard(() => ShowPcs("专项读数"))));
            if (preset.Length == 0)
                list.Add(Row("填写检查记录",() => Guard(() => ShowPcs("检查证据"))));
            return;
        }
        bool positions = item.Number == 36, spectrum = item.Number is 20 or 57;
        const string cols = "1.25*,2*,*,0.9*,*,*,*";
        const int pageSize = 15;
        int index = Array.IndexOf(cases, current!);
        int page = index / pageSize;
        if (cases.Length > pageSize)
        {
            int pages = (cases.Length + pageSize-1) / pageSize;
            void Move(int value)
            {
                _caseId = cases[Math.Clamp(value, 0, pages-1)*pageSize].Id;
                Refresh();
            }
            var jump = PcsChoice(Enumerable.Range(1,pages).Select(i => $"第 {i} 页").ToArray(), $"第 {page+1} 页");
            ChangePcsSelection(jump, Move);
            list.Add(PcsLine("90,125,90,*", Key("上一页", () => Guard(() => Move(page-1))), jump,
                Key("下一页", () => Guard(() => Move(page+1))), PcsCell($"共 {pages} 页")));
        }
        list.Add(PcsBand(SpecLine(cols, ["编号", "模式", "直流 V", "功率 %", positions ? "位置数" : "时长 s", spectrum ? "谱线行" : positions ? "序号步长" : "周期 ms", "记录"])));
        foreach (var c in cases.Skip(page * pageSize).Take(pageSize))
        {
            var select = Row(c.Id, () => Guard(() => { _caseId = c.Id; Refresh(); }), c == current);
            select.ToolTipText = c.Id;
            var line = PcsLine(cols, select, PcsCell(c.Mode), PcsCell(c.DcV == 0 ? "—" : N(c.DcV)), PcsCell($"{c.Level:G6}"),
                PcsCell(N(c.DurationMs / (positions ? 1 : 1000))), PcsCell(N(spectrum ? c.Count : c.PeriodMs)),
                PcsCell(c.Capture?.Source ?? "缺记录", c.Capture == null ? 0x9F5200u : 0x00694Cu));
            if (c == current) list.Add(PcsBand(line));
            else list.Add(line);
        }
        list.Add(Row(_showFindings ? "收起复算结果" : "查看复算结果", () => Guard(() => { _showFindings = !_showFindings; Refresh(); })));
        if (_showFindings && Project.Inspections != null)
        {
            var chapter = _preview?.Pcs?.Chapters.SingleOrDefault(c => c.Item.Number == item.Number);
            if (chapter == null || chapter.Rows.Length == 0)
                list.Add(Hint(_running ? "正在复算" : "暂无本次已核验结果。请启用本项并点击工具栏的“复算”。"));
            else
            {
                list.Add(Section($"已核验    {_preview!.Pcs!.Version}    ·    执行 {chapter.Executions} 次    ·    {chapter.Status}"));
                list.Add(PcsBand(SpecLine("2*,1.4*,2*,0.8*", ["结果","读数","依据 / 算式","判定"])));
                HistoryItems(list,chapter.Rows,row =>
                {
                    var line = PcsLine("2*,1.4*,2*,0.8*",PcsCell(row.Name),PcsCell($"{row.Value} {row.Unit}"),
                        PcsCell(row.Limits),PcsCell(row.Verdict,row.Verdict switch
                        {
                            "合格" => 0x00694C, "超限" => 0xBA2735, "待复核" => 0x9F5200, _ => 0x516D89
                        }));
                    line.ToolTipText = $"{row.Node}    {row.Step}    {row.Raw} {row.Unit}";
                    return line;
                });
            }
        }
        else if (_showFindings)
        {
            var results = plan.Evaluate(item, default);
            const string detail = "2*,1.4*,2*,0.8*";
            const int size = 20;
            int last = (results.Length - 1) / size;
            _findingsPage = Math.Clamp(_findingsPage, 0, last);
            if (last > 0)
                list.Add(PcsLine("100,100,*",
                    Key("上一页", () => Guard(() => { _findingsPage--; Refresh(); })),
                    Key("下一页", () => Guard(() => { _findingsPage++; Refresh(); })),
                    PcsCell($"第 {_findingsPage+1} / {last+1} 页，共 {results.Length} 条")));
            list.Add(PcsBand(SpecLine(detail, ["结果", "读数", "依据 / 算式", "判定"])));
            foreach (var f in results.OrderBy(f => f.Verdict == TestVerdict.NotEvaluated).Skip(_findingsPage * size).Take(size))
                list.Add(PcsLine(detail, PcsCell(f.Name), PcsCell(f.Reading), PcsCell(f.Rule), PcsCell(f.Status, f.Verdict switch
                {
                    TestVerdict.Pass => 0x00694C, TestVerdict.Fail => 0xBA2735, TestVerdict.Indeterminate => 0x9F5200, _ => 0x516D89
                })));
        }
        if (current == null) return;
        props.Add(Section("当前工况    " + current.Id), Hint(current.Description + $"    {current.Count} 点"));
        props.Add(Row(current.Capture == null ? "导入采集记录" : "查看采集记录", () => Guard(() => ShowPcs("采集记录"))));
        if (current.Capture is { } cap)
        {
            props.Add(Hint($"{cap.Source} · {cap.Clock}"), Hint(string.Join("   ", cap.Mapping.Select(m => m.Channel))),
                Row("移除当前记录", () => Guard(() => SetCase(plan, current, current with { Capture = null }))),
                Hint("修改工况前需先移除记录。复制工况仅保留参数。"));
        }
        else
        {
            var id = Field(props, "编号", current.Id);
            var mode = Field(props, "运行模式", current.Mode);
            var volts = Field(props, "直流电压 (V)", N(current.DcV));
            var level = Field(props, "功率 (% Pn)", N(current.Level));
            var duration = Field(props, positions ? "位置数" : "记录时长 (s)", N(current.DurationMs / (positions ? 1 : 1000)));
            var period = Field(props, spectrum ? "谱线行数" : positions ? "序号步长" : "记录周期 (ms)", N(spectrum ? current.Count : current.PeriodMs));
            duration.IsEnabled = period.IsEnabled = !positions;
            props.Add(Key("更新工况", () => Guard(() => SetCase(plan, current, current with
            {
                Id = id.Text.Trim(), Mode = mode.Text.Trim(), DcV = Number(volts), Level = Number(level),
                DurationMs = Number(duration) * (positions ? 1 : 1000), PeriodMs = spectrum ? 1 : Number(period),
                Lines = spectrum ? int.Parse(period.Text) : 0
            }))));
        }
        props.Add(Row("复制工况", () => Guard(() => SetCase(plan, null, current with
            { Id = PcsPlan.FreeId(current.Id, plan.Cases), Capture = null }))));
        if (current.Capture == null) props.Add(Row("删除工况", () => Guard(() => SetCase(plan, current, null))));
        if (item.Number is 27 or 28 or 29) RideFields(plan, props);
    }
}
