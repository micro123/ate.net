using Ate.Controls;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void ConfigureStations()
    {
        var host = Shell.Find<Border>("StationSettings");
        void Show(bool editing)
        {
            Shell.Find<MenuBar>("Menus").IsEnabled = Shell.Find<Toolbar>("MainBar").IsEnabled =
                Shell.Find<DockLayout>("Workspace").IsEnabled = !editing;
            host.Visible = editing;
        }
        host.Child = new StationEditor(StationPlan.For(Project), Stations, ChooseStations,
            profile => StationPlan.For(Project, profile), profile =>
            {
                Stations = profile;
                SelectTarget(StationIds[0]);
                Refresh();
                Status = Stations == null ? "已恢复程序默认工位。" :
                    $"当前工程使用 {StationIds.Length} 个仿真工位。工位配置请单独导出，切换工程后恢复默认。";
            }, () =>
            {
                host.Child = null;
                Show(false);
            });
        Show(true);
    }

    private void OperatorEditor(Panel tools, ScrollViewer board, Panel props)
    {
        if (_designCards) { DashboardEditor(tools, board, props); return; }
        tools.Add(Row("工位与仪器", () => Guard(ConfigureStations)), Row("设计信息卡", () => Guard(() => { _designCards = true; Refresh(); })));
        var plan = Project.Operation;
        bool single = plan.Order.Length == 1;
        bool tiled = plan.Layout == "tiles";
        void Layout(string layout) => Edit(Project with { Operator = plan with { Layout = layout } });
        if (!single) tools.Add(Section("工位布局"), Row("纵向列表", () => Guard(() => Layout("rows")), !tiled),
            Row(Stations == null ? "四宫格" : "双列卡片", () => Guard(() => Layout("tiles")), tiled));
        var panel = new Panel { Padding = new(16), Spacing = 10 };
        board.Content = panel;
        var ids = StationIds;
        int rows = tiled ? (ids.Length + 1) / 2 : ids.Length;
        var grid = new Grid { ColumnSpec = tiled ? "*,*" : "*", RowSpec = string.Join(",", ids.Take(rows).Select(_ => "*")),
            Height = rows * (tiled ? 152 : 76) };
        var captionText = Stations == null || plan.Caption != Ate.Scripts.OperatorPlan.Default.Caption ? plan.Caption : $"{ids.Length} 工位仿真";
        var startText = Stations == null ? plan.StartLabel : Stations.Mode == StationMode.Independent ? "独立启动" : "整批启动";
        panel.Add(Section(captionText), grid, Section(startText + (plan.Review ? "    ·    结果签收" : "")));
        if (single) panel.Add(Hint(Project.HasPanel
            ? "联合仿真仅使用本机 A 工位。运行前须在本机安装 GUI 自动化组件并启用直流监视器。"
            : "检测方案使用 A 工位。发布包只复算已冻结的记录，检查步骤与签收配置仍然有效。"));
        var slots = new Dictionary<Button, string>();
        void Highlight(Button card, bool selected)
        {
            card.NormalColor = Color.FromRgb(selected ? 0xDCECFBu : 0xFFFFFFu);
            card.BorderColor = Color.FromRgb(selected ? 0x075FABu : 0xACC1D5u);
        }
        foreach (string station in ids)
        {
            int i = slots.Count;
            var slot = Key($"工位 {station}     {plan.Prefix}序列号     等待", () => Guard(() =>
            {
                if (Station == station) return;
                SelectTarget(station);
                foreach (var (card, id) in slots) Highlight(card, id == Station);
                Transport();
                Status = $"仿真工位 {station}    ·    拖动卡片可交换扫码顺序。";
            }));
            slot.ToolTipText = $"工位 {station}  ·  单击选为仿真目标，拖动交换位置";
            Highlight(slot, station == Station);
            slot.Height = tiled ? 140 : 64;
            slot.Margin = new(6);
            Grid.SetColumn(slot, tiled ? i % 2 : 0);
            Grid.SetRow(slot, tiled ? i / 2 : i);
            grid.Add(slot);
            slots[slot] = station;
            slot.PointerUp += (_, e) =>
            {
                if (!slot.IsPressed) return;
                var target = slots.FirstOrDefault(pair => pair.Key.WindowBounds.Contains(e.WindowPosition)).Value;
                if (target == default || target == station) return;
                if (Stations != null)
                {
                    var moved = ids.ToArray();
                    int index = Array.IndexOf(ids, target);
                    (moved[i], moved[index]) = (moved[index], moved[i]);
                    Guard(() => { Stations = Stations with { Stations = moved }; Refresh(); });
                    return;
                }
                var order = plan.Order.ToCharArray();
                int j = plan.Order.IndexOf(target, StringComparison.Ordinal);
                (order[i], order[j]) = (order[j], order[i]);
                Guard(() => Edit(Project with { Operator = plan with { Order = new string(order) } }));
            };
        }
        var caption = Field(props, "操作台标题", plan.Caption);
        var start = Field(props, "启动键", plan.StartLabel);
        var prefix = Field(props, "序列号前缀", plan.Prefix);
        var checks = Field(props, "准备步骤（用逗号分隔）", string.Join("，", plan.Checks));
        var unique = Options(props, "序列号排重", ["同批", "跨批"], plan.Unique ? "跨批" : "同批");
        var review = Options(props, "结果签收", ["关闭", "开启"], plan.Review ? "开启" : "关闭");
        props.Add(Key("应用设置", () => Guard(() => Edit(Project with
        {
            Operator = Project.Operator with
            {
                Caption = caption.Text.Trim(), StartLabel = start.Text.Trim(), Prefix = prefix.Text.Trim(),
                Checks = [..checks.Text.Split([',','，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
                Unique = unique.SelectedIndex == 1, Review = review.SelectedIndex == 1
            }
        }))));
        Status = Project.HasPanel ? "本机联合仿真    ·    A 工位" :
            Stations != null ? "单击选择仿真工位，拖动交换位置。接线跟随工位名，调整后请从“工位与仪器”导出配置。" : single ? "单台 PCS 操作台" : "拖动卡片交换工位。发布后 Runner 按此顺序扫码，并显示各工位的实际结果。";
    }
}
