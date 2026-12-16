using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private string _pcsPage = "项目清单";
    private string _pcsGroup = "全部项目";
    private string _pcsQuery = "";
    private int _pcsNumber;
    private string _caseId = "";

    // Build the next controls after the selector has finished publishing property changes.
    private void ChangePcsSelection(ComboBox select, Action<int> next)
    {
        var owner = Shell.Find<ScrollViewer>("Tools").Content;
        select.SelectionChanged += (_, _) => _dispatcher.TryPost(() =>
        {
            if (select.SelectedIndex >= 0 && Shell.Find<ScrollViewer>("Tools").Content == owner)
                Guard(() => next(select.SelectedIndex));
        });
    }

    private void ShowPcs(string page)
    {
        Page = "检测方案";
        _upgrade = null;
        _pcsPage = page;
        Refresh();
        foreach (string area in new[] { "Board", "Inspector", "Tools" })
            Shell.Find<ScrollViewer>(area).VerticalOffset = 0;
    }

    private void NewPcs(VisualProject project)
    {
        Replace(project, null);
        ShowPcs("项目清单");
    }

    private void PcsTemplates(Panel list)
    {
        list.Add(Section("储能变流器    GB/T 34133—2023   ·   GB/T 34120—2023"));
        list.Add(Row("PCS · 型式检验", () => Guard(() => NewPcs(new PcsPlan().Create("PCS-Type")))),
            Row("PCS · 出厂检验", () => Guard(() => NewPcs(new PcsPlan { Factory = true }.Create("PCS-Factory")))),
            Row("PCS · 自选项目", () => Guard(() => NewPcs(new PcsPlan().Create("PCS-Custom", [])))));
        list.Add(Row("PCS · 完整检测方案", () => Guard(() => NewPcs(PcsExamples.Complete()))));
        void Demo(VisualProject project)
        {
            Replace(project, null);
            ShowPcs("工况表");
        }
        list.Add(Row("PCS · 效率与损耗仿真", () => Guard(() => Demo(PcsExamples.Power()))),
            Row("PCS · 启停与有功控制仿真", () => Guard(() => Demo(PcsExamples.Control()))));
    }

    private static TextBlock PcsTitle(string text) => new()
    {
        Text = text, FontSize = 19, Foreground = Color.FromRgb(0x123B62),
        Margin = new(5, 2, 5, 4), Wrap = false, ScrollOnOverflow = true, ToolTipText = text
    };

    private static TextBlock Hint(string text) => new() { Text = text, Wrap = true, Margin = new(5, 3), Foreground = Color.FromRgb(0x45627B) };

    private static Grid PcsLine(string columns, params Control[] content)
    {
        var grid = new Grid { ColumnSpec = columns, Height = 34 };
        for (int i = 0; i < content.Length; i++)
        {
            Grid.SetColumn(content[i], i);
            grid.Add(content[i]);
        }
        return grid;
    }

    private static TextBlock PcsCell(string label, uint color = 0x293F56) => new()
    {
        Text = label, Wrap = false, ScrollOnOverflow = true, ToolTipText = label,
        VerticalAlignment = Alignment.Center, Margin = new(5, 0), Foreground = Color.FromRgb(color)
    };

    private static Border PcsBand(Control child, uint color = 0xE4EEF7) =>
        new() { Child = child, BackgroundColor = Color.FromRgb(color) };

    private void PcsWorkspace(Panel tools, ScrollViewer board, Panel props)
    {
        var list = new Panel { Padding = new(12), Spacing = 4 };
        board.Content = list;
        if (_upgrade is { } upgrade) { ReviewUpgrade(upgrade,tools,list,props); return; }
        if (Project.InspectionPlan() is not { } plan)
        {
            list.Add(PcsTitle("储能变流器检测方案"), Hint("新建工程后，可按型号筛选项目，编排工况并复核检测记录。"));
            list.Add(Key("从 PCS 组件包启用方案",() => Guard(ChooseInspectionLibrary)));
            PcsTemplates(list);
            list.Add(Section("保留当前序列"), Row("为当前工程添加检测方案", () => Guard(() =>
                Edit(Project with { Pcs = new(), Template = Project.Template ?? PcsPlan.StandardReport }))));
            props.Add(Section("方法与判据"), Hint("GB/T 34133—2023   检测方法\nGB/T 34120—2023   技术要求"));
            return;
        }

        var catalog = ActiveCatalog;
        if (catalog == null) tools.Add(Section("储能变流器"),Row("升级为组件工程",() => Guard(ChooseInspectionLibrary)));
        else tools.Add(Row(catalog.Calculation + " · 查看引用",() => Guard(() => ShowLibrary(Project.Inspections!.Package))));
        foreach (var pair in (catalog?.Panels ?? PcsLibrary.Panels).Chunk(2))
            tools.Add(PcsLine("*,*", pair.Select(panel =>
            {
                string page = PcsLibrary.Panels.Single(p => p.Key == panel.Key).Title;
                return Row(panel.Title,() => Guard(() => ShowPcs(page)),page == _pcsPage);
            }).ToArray()));
        if (_pcsPage == "项目清单") { PcsSelection(plan, tools, list, props); return; }
        if (_pcsPage == "试验条件") { PcsConditions(plan, list, props); return; }
        if (_pcsPage == "仪器清单") { PcsInstruments(plan, list, props); return; }
        if (_pcsPage == "准备清单") { PcsPreparationPage(plan, list, props); return; }
        var numbers = Project.Blocks.Where(b => b.IsPcsItem()).Select(b => PcsCatalog.Resolve(b).Number)
            .Concat(plan.Cases.Select(c => c.Item)).Concat((plan.Measurements ?? []).Select(r => r.Spec.Item))
            .Concat(plan.Evidence.Select(e => int.Parse(e.CheckId.AsSpan(1,2)))).Distinct().ToArray();
        if (numbers.Length == 0)
        {
            list.Add(Hint("请在项目清单中点击序号，至少选择一个项目。"));
            return;
        }
        if (!numbers.Contains(_pcsNumber)) _pcsNumber = numbers[0];
        var names = numbers.Select(n => $"{n:00}  {PcsCatalog.Item(n).Title}").ToArray();
        var selected = Options(tools, "检测项目", names, names[Array.IndexOf(numbers, _pcsNumber)]);
        ChangePcsSelection(selected, index =>
        {
            _pcsNumber = numbers[index];
            _findingsPage = 0;
            ShowPcs(_pcsPage);
        });
        var item = PcsCatalog.Item(_pcsNumber);
        var cases = plan.Cases.Where(c => c.Item == item.Number).ToArray();
        var current = cases.FirstOrDefault(c => c.Id == _caseId) ?? cases.FirstOrDefault();
        _caseId = current?.Id ?? "";
        list.Add(PcsTitle($"{item.Method}   {item.Title}   /   {_pcsPage}"));
        if (!Project.Blocks.Any(b => b.IsPcsItem() && PcsCatalog.Resolve(b).Number == _pcsNumber))
            list.Add(Hint("此项目已从序列中移除。数据仍保留，重新选入后才能运行。"));
        if (_pcsPage == "检查证据") { PcsEvidenceEditor(plan, item, list, props); return; }
        if (_pcsPage == "专项读数") { PcsMeasurementEditor(plan,item,list,props); return; }
        if (_pcsPage != "工况表" && current != null)
        {
            var choose = Options(tools, "当前工况", cases.Select(c => c.Id).ToArray(), current.Id);
            ChangePcsSelection(choose, index =>
            {
                _caseId = cases[index].Id;
                ShowPcs(_pcsPage);
            });
            tools.Add(Hint(current.Description));
        }
        switch (_pcsPage)
        {
            case "判据" or "时序曲线" or "点表映射" or "设备采集" when current is { Ordinal: true }:
                list.Add(Hint("测点数据按序号排列。请在工况表复算每一测点。")); break;
            case "工况表": PcsCases(plan, item, cases, current, tools, list, props); break;
            case "点表映射" when current != null: PcsPointEditor(plan, current, list, props); break;
            case "设备采集" when current != null: PcsAcquisition(plan, current, list, props); break;
            case "采集记录" when current != null: PcsRecording(plan, current, tools, list, props); break;
            case "时序曲线" when current != null: PcsTimeline(plan, current, list, props); break;
            case "判据" when current != null: PcsRuleEditor(plan, current, list, props); break;
            default: list.Add(Hint("请先在工况表中添加或选择工况。")); break;
        }
    }

    private void PcsSelection(PcsPlan plan, Panel tools, Panel list, Panel props)
    {
        var current = Project.Blocks.Where(b => b.IsPcsItem()).ToArray();
        var catalog = ActiveCatalog;
        var items = catalog == null ? PcsCatalog.All : catalog.Sections.Select(s => PcsCatalog.All.Single(i => PcsLibrary.Key(i.Number) == s.Node)).ToArray();
        bool Listed(PcsItem item,PcsPlan p) => InspectionSectionFor(item.Number) is { } info
            ? p.Factory ? info.Factory : info.Modes.Contains(p.Mode) : item.Listed(p.Mode,p.Factory);
        var included = current.Select(n => PcsCatalog.Resolve(n).Number).ToHashSet();
        string inspection = plan.Factory ? "出厂检验" : "型式检验";
        list.Add(PcsTitle($"{inspection}    {plan.Category}  ·  {plan.Mode}  ·  {N(plan.RatedKW)} kW"),
            Hint($"已编排 {included.Count} 项    表 19 列出 {items.Count(i => Listed(i,plan))} 项    请按产品分类和功能核对适用性"));
        string[] groups = ["全部项目", "已编排", "表 19 所列", ..items.Select(s => s.Group).Distinct()];
        var group = Options(tools, "项目分组", groups, _pcsGroup);
        var search = Field(tools, "项目名称或条款", _pcsQuery);
        var summary = Section("");
        int[] selectedItems = Project.EnabledInspections();
        tools.Add(summary, Section($"已启用 {selectedItems.Length} 项"),
            Row("补齐所选标准工况", () => Guard(() =>
                Edit(Project with { Pcs = selectedItems.Aggregate(plan,(p,n) => p.AddPreset(n)) }))),
            Row("仿真所选缺失工况", () => Guard(() => SimulatePcsCases(plan,selectedItems))),
            Hint("只补空白预设。现场数据和仿真来源分开核对。"),
            Row("导出工况模板 ZIP", () => Guard(() => ExportPcsTemplates(plan,selectedItems))),
            Row("批量导入 CSV", () => Guard(() => ImportPcsRecordings(plan,selectedItems))),
            Hint("按工况编号命名，如 T34-01.csv。仅勾选符合模板单位的文件，原记录不会被覆盖。"));
        void Change(PcsPlan next, HashSet<int> selected)
        {
            var blocks = Project.Blocks.ToList();
            if (current.Any(n => n.Parent != "" && !selected.Contains(PcsCatalog.Resolve(n).Number)))
                throw new InvalidDataException("请先在序列中移除组内项目，避免改变自定义流程");
            blocks.RemoveAll(n => n.IsPcsItem() && !selected.Contains(PcsCatalog.Resolve(n).Number));
            var ids = blocks.Select(b => b.Id).ToHashSet();
            foreach (int number in selected.Except(included).Order())
            {
                string id = "pcs" + number;
                for (int suffix = 2; !ids.Add(id); suffix++) id = $"pcs{number}_{suffix}";
                int end = blocks.FindIndex(b => b.Kind == BlockKind.Cleanup);
                blocks.Insert(end < 0 ? blocks.Count : end, PcsPlan.Inspection(number, id));
            }
            Edit(Project with { Pcs = next, Blocks = [..blocks] },
                ids.Contains(Selected) ? Selected : blocks.FirstOrDefault()?.Id ?? "");
        }
        const string columns = "60,2.7*,1.1*,*,*,0.9*";
        list.Add(PcsBand(SpecLine(columns, ["选择", "检测项目", "分组", "方法", "要求", "适用性"])));
        var rows = new List<(PcsItem Item, Control Row)>();
        foreach (var item in items)
        {
            bool active = included.Contains(item.Number);
            bool listed = Listed(item,plan);
            var select = Row((active ? "✓ " : "   ") + item.Number.ToString("D2"), () => Guard(() =>
            {
                var selection = included.ToHashSet();
                if (!selection.Remove(item.Number)) selection.Add(item.Number);
                Change(plan, selection);
            }), active);
            select.ToolTipText = active ? "从序列移除" : "加入测试序列";
            var status = PcsCell(!listed ? "自选" : item.Qualification(plan) != null ? "需核对" : "表内",
                !listed ? 0x5C7188u : item.Qualification(plan) != null ? 0x995100u : 0x006D51u);
            status.ToolTipText = item.Qualification(plan) ?? status.Text;
            var title = Row(item.Title, () => Guard(() =>
            {
                var node = current.FirstOrDefault(n => PcsCatalog.Resolve(n).Number == item.Number);
                if (node == null) { Status = "先点击序号加入测试序列"; return; }
                Page = "测试序列";
                Select(node.Id);
                if (Shell.Find<ScrollViewer>("Board").Content is TreeDataGrid<string> tree && tree.SelectedIndex >= 0)
                    tree.ScrollIntoView(tree.SelectedIndex);
            }));
            title.ToolTipText = item.Title + "   定位到测试序列";
            var line = PcsLine(columns, select, title, PcsCell(item.Group), PcsCell(item.Method), PcsCell(item.Requirement), status);
            rows.Add((item, line));
            list.Add(line);
        }
        void Filter()
        {
            _pcsGroup = group.SelectedItem as string ?? groups[0];
            _pcsQuery = search.Text.Trim();
            foreach (var (item, row) in rows)
                row.Visible = (_pcsGroup == groups[0] || _pcsGroup == item.Group ||
                    _pcsGroup == groups[1] && included.Contains(item.Number) ||
                    _pcsGroup == groups[2] && Listed(item,plan)) &&
                    $"{item.Title} {item.Requirement} {item.Method}".Contains(_pcsQuery, StringComparison.OrdinalIgnoreCase);
            summary.Text = $"显示 {rows.Count(r => r.Row.Visible)} / {rows.Count} 项";
        }
        group.SelectionChanged += (_, _) => Filter();
        search.Observe(TextBox.TextProperty, _ => Filter());
        Filter();
        tools.Add(Row("加入筛选结果", () => Guard(() =>
            Change(plan, included.Union(rows.Where(r => r.Row.Visible).Select(r => r.Item.Number)).ToHashSet()))));
        tools.Add(Hint("点序号增删项目\n点名称定位步骤\n自选项目也会执行"));

        props.Add(PcsTitle("型号与工况"));
        var type = Options(props, "检验类型", ["型式检验", "出厂检验"], inspection);
        var mode = Options(props, "连接方式", PcsCatalog.Modes, plan.Mode);
        var category = Options(props, "接入类别", PcsCatalog.Categories, plan.Category);
        var outdoor = Options(props, "安装环境", ["户内", "户外"], plan.Outdoor ? "户外" : "户内");
        var power = Field(props, "额定功率 (kW)", N(plan.RatedKW));
        var vac = Field(props, "交流额定电压 (V)", N(plan.RatedV));
        var amps = Field(props, "交流额定电流 (A)", N(plan.RatedA));
        var low = Field(props, "最小直流电压 (V)", N(plan.MinDcV));
        var high = Field(props, "最大直流电压 (V)", N(plan.MaxDcV));
        var max = Field(props, "最大直流电流 (A)", N(plan.MaxDcA));
        var minimum = Field(props, "最小运行功率 (kW)", N(plan.MinimumKW));
        var aux = Field(props, "外部辅助供电 (V)", N(plan.AuxV));
        var charge = Field(props, "最大充电功率 (% Pn)", N(plan.ChargeLimitPercent));
        var discharge = Field(props, "最大放电功率 (% Pn)", N(plan.DischargeLimitPercent));
        props.Add(Section("50% Pn 下的无功能力"), Hint("填写幅值，留 0 时仅供仿真估算。"));
        var ql = Field(props, "最大感性 (kvar)", N(plan.InductiveKvar));
        var qc = Field(props, "最大容性 (kvar)", N(plan.CapacitiveKvar));
        PcsPlan Read() => plan.UpdatePresets(plan with
        {
            Factory = type.SelectedIndex == 1, Mode = PcsCatalog.Modes[mode.SelectedIndex],
            Category = PcsCatalog.Categories[category.SelectedIndex], Outdoor = outdoor.SelectedIndex == 1,
            RatedKW = Number(power), RatedV = Number(vac), RatedA = Number(amps),
            AuxV = Number(aux),
            MinDcV = Number(low), MaxDcV = Number(high), MaxDcA = Number(max), MinimumKW = Number(minimum),
            ChargeLimitPercent = int.Parse(charge.Text), DischargeLimitPercent = int.Parse(discharge.Text),
            InductiveKvar = Number(ql), CapacitiveKvar = Number(qc)
        });
        props.Add(Key("应用参数并保留选项", () => Guard(() => Edit(Project with { Pcs = Read() }))),
            Row("按表 19 重新选项", () => Guard(() =>
            {
                var next = Read();
                Change(next, items.Where(i => Listed(i,next)).Select(i => i.Number).ToHashSet());
            })), Hint("重新选项会按类型替换已选检测项目。参与计算前请应用参数。"));
    }
}
