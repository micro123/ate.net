using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void PcsPreparationPage(PcsPlan plan, Panel list, Panel props)
    {
        var items = Project.EnabledInspections();
        var results = items.Select(plan.Prepare).ToArray();
        var issues = plan.LabIssues(items).ToArray();
        var suggested = plan.SuggestedRoles(items);
        list.Add(PcsTitle("检测准备清单"),Hint("仅核对已启用项目。点项目查看工况，点复核列填写检查证据，点测点列录入专项读数。"),
            PcsBand(PcsLine("1.1*,1.5*,1.4*,1.1*",PcsCell($"已启用 {results.Length} 项"),
                PcsCell($"记录 {results.Sum(r => r.Recorded)} / {results.Sum(r => r.Expected)} 组"),
                PcsCell($"复核 {results.Sum(r => r.Verified)} / {results.Sum(r => r.Checks)} 条"),
                PcsCell($"条件待补 {issues.Length} 项"))));
        if (items.Length == 0) list.Add(Row("选择检测项目",() => Guard(() => ShowPcs("项目清单"))));
        else
        {
            var filters = PcsChoice(["全部项目","记录待处理","检查单未齐","混合来源","适用性待核","专项读数"],"");
            var search = new TextBox { Height=32 };
            var count = PcsCell("");
            list.Add(PcsLine("145,80,*,100",filters,PcsCell("搜索"),search,count));
            const string cols = "2.05*,1*,.85*,.72*,1.22*,1.14*";
            list.Add(PcsBand(SpecLine(cols,["项目","记录","复核","测点","来源","提示"])));
            var rows = new List<(PcsPreparation Result,Grid Row,bool Special)>();
            foreach (var r in results)
            {
                var item = r.Item;
                bool special = PcsPlan.Measures.Values.Any(s => s.Item == item.Number);
                void Go(string page) => Guard(() =>
                {
                    _pcsNumber = item.Number;
                    _caseId = "";
                    _findingsPage = 0;
                    ShowPcs(page);
                });
                var name = Row($"{item.Number:00}  {item.Title}",() => Go("工况表"));
                name.ToolTipText = item.Title + "   §" + item.Method;
                var manual = Row(r.Evidence,() => Go("检查证据"));
                var attention = PcsCell(r.Attention,r.Attention == "待复算" ? 0x075FABu : 0x995100u);
                attention.ToolTipText = r.Applicability ??
                    $"重复 {r.Conflict} 组，额外 {r.Extra} 组。记录量仅计通道已齐且唯一匹配的工况。";
                string sources = r.Sources.Length > 0 ? string.Join("、",r.Sources) : r.Points > 0 ? "专项报告" : "—";
                var line = PcsLine(cols,name,PcsCell(r.Coverage),manual,
                    special ? Row(r.Points.ToString(),() => Go("专项读数")) : PcsCell("—"),PcsCell(sources),attention);
                list.Add(line);
                rows.Add((r,line,special));
            }
            void Filter()
            {
                string query = search.Text.Trim();
                foreach (var (r,row,special) in rows)
                {
                    bool show = filters.SelectedIndex switch
                    {
                        1 => r.NeedsData, 2 => r.Verified < r.Checks, 3 => r.Sources.Length > 1,
                        4 => r.Applicability != null, 5 => special, _ => true
                    };
                    row.Visible = show && $"{r.Item.Number:00} {r.Item.Title} {r.Item.Method} {r.Item.Requirement}"
                        .Contains(query,StringComparison.OrdinalIgnoreCase);
                }
                count.Text = $"显示 {rows.Count(row => row.Row.Visible)} 项";
            }
            filters.SelectionChanged += (_,_) => Filter();
            search.Observe(TextBox.TextProperty,_ => Filter());
            Filter();
        }
        list.Add(Hint("仅计有记录、未重复且预设通道齐备的工况。复核数含已复核的不适用和不符合。资料齐备后仍需复算。"));
        props.Add(Section("资料与条件"),Row("填写试验条件",() => Guard(() => ShowPcs("试验条件"))),
            Row("查看仪器清单",() => Guard(() => ShowPcs("仪器清单"))));
        foreach (string issue in issues) props.Add(Hint(issue));
        if (suggested.Length == 0) return;
        props.Add(Section("专用设备提示"),Hint("按场地和方案登记适用设备，或在检查单中引用等效外部材料。"));
        foreach (string role in suggested)
            props.Add(Row("登记  " + role,() => Guard(() =>
            {
                _pcsInstrument = null;
                _suggestedRole = role;
                ShowPcs("仪器清单");
            })));
    }
}
