using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void OperatorEditor(Panel tools, ScrollViewer board, Panel props)
    {
        if (_designCards) { DashboardEditor(tools, board, props); return; }
        tools.Add(Row("设计信息卡", () => Guard(() => { _designCards = true; Refresh(); })));
        bool single = Project.Pcs != null;
        var plan = single ? Project.Operator.PcsLayout() : Project.Operator;
        bool tiled = plan.Layout == "tiles";
        void Layout(string layout) => Edit(Project with { Operator = plan with { Layout = layout } });
        if (!single) tools.Add(Section("工位布局"), Row("纵向列表", () => Guard(() => Layout("rows")), !tiled),
            Row("四宫格", () => Guard(() => Layout("tiles")), tiled));
        var panel = new Panel { Padding = new(16), Spacing = 10 };
        board.Content = panel;
        var grid = new Grid { ColumnSpec = tiled ? "*,*" : "*", RowSpec = tiled ? "*,*" : "*,*,*,*", Height = 304 };
        if (single) { grid.RowSpec = "*"; grid.Height = 80; }
        panel.Add(Section(plan.Caption), grid, Section(plan.StartLabel + (plan.Review ? "    ·    结果签收" : "")));
        if (single) panel.Add(Hint("检测方案使用 A 工位。发布包只复算已冻结的记录，检查步骤与签收配置仍然有效。"));
        var slots = new Dictionary<Button, char>();
        foreach (char station in plan.Order)
        {
            int i = plan.Order.IndexOf(station);
            var slot = Key($"工位 {station}     {plan.Prefix}序列号     等待", () => { });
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
                var order = plan.Order.ToCharArray();
                int j = plan.Order.IndexOf(target);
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
        Status = single ? "单台 PCS 操作台" : "拖动卡片交换工位。发布后 Runner 按此顺序扫码，并显示各工位的实际结果。";
    }
}
