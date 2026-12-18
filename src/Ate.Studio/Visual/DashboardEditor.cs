using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private bool _designCards;
    private int _card = -1, _zoom = 100;

    private void DashboardEditor(Panel tools, ScrollViewer board, Panel props)
    {
        var tiles = Project.Dashboard;
        board.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        var grid = new Grid
        {
            Width = 6 * _zoom, Height = 3 * _zoom,
            ColumnSpec = string.Join(",", Enumerable.Repeat("*", DashboardLayout.Columns)),
            RowSpec = string.Join(",", Enumerable.Repeat("*", DashboardLayout.Rows))
        };
        for (int i = 0; i < DashboardLayout.Columns * DashboardLayout.Rows; ++i)
        {
            var cell = new Border { Margin = new(1), BackgroundColor = Color.FromRgb(0xECF2F8) };
            Grid.SetColumn(cell, i % DashboardLayout.Columns);
            Grid.SetRow(cell, i / DashboardLayout.Columns);
            grid.Add(cell);
        }
        board.Content = grid;
        void SelectCard(int i) { _card = i; Refresh(); }
        void Save(int i, Tile tile)
        {
            var next = tiles.ToList();
            if (i == tiles.Length) next.Add(tile); else next[i] = tile;
            var cards = next.ToArray();
            DashboardLayout.Validate(cards);
            _card = i;
            Edit(Project with { Dashboard = cards });
        }
        void Drag(Button button, int i, Tile tile)
        {
            button.PointerUp += (_, e) =>
            {
                var area = grid.WindowBounds;
                if (!button.IsPressed || !area.Contains(e.WindowPosition) || button.WindowBounds.Contains(e.WindowPosition)) return;
                int x = (int)((e.WindowPosition.X - area.X) * DashboardLayout.Columns / area.Width);
                int y = (int)((e.WindowPosition.Y - area.Y) * DashboardLayout.Rows / area.Height);
                Guard(() => Save(i, tile with
                {
                    X = Math.Clamp(x - tile.Width / 2, 0, DashboardLayout.Columns - tile.Width),
                    Y = Math.Clamp(y - tile.Height / 2, 0, DashboardLayout.Rows - tile.Height)
                }));
            };
        }
        tools.Add(Row("返回工位布局", () => Guard(() => { _designCards = false; Refresh(); })),
            Section("拖到右侧网格"));
        string source = Stations == null ? "A" : DashboardLayout.Current;
        foreach (var field in new[] { "文本", "状态 " + source, "序列号 " + source, "摘要 " + source })
        {
            var tile = new Tile(field, 0, 0, 6, 2, field == "文本" ? "说明" : "");
            var add = Row("添加" + field.Split(' ')[0], () => Guard(() =>
            {
                for (int y = 0; y <= DashboardLayout.Rows - tile.Height; ++y)
                    for (int x = 0; x <= DashboardLayout.Columns - tile.Width; ++x)
                        if (!tiles.Any(t => t.X < x + tile.Width && t.X + t.Width > x && t.Y < y + tile.Height && t.Y + t.Height > y))
                        { Save(tiles.Length, tile with { X = x, Y = y }); return; }
                Status = "空白区域不足";
            }));
            Drag(add, tiles.Length, tile);
            tools.Add(add);
        }
        tools.Add(Section($"预览缩放    {_zoom}%"), Row("放大", () => { _zoom = Math.Min(175, _zoom + 25); Refresh(); }),
            Row("缩小", () => { _zoom = Math.Max(50, _zoom - 25); Refresh(); }));
        string Preview(Tile tile) => DashboardLayout.Display(tile, Station, id =>
            (Project.Operator.Prefix + "001-" + id, id == Project.FaultStation ? "超限" : "合格",
                id == Project.FaultStation ? "4.92 V" : "5.01 V"));
        for (int i = 0; i < tiles.Length; ++i)
        {
            int index = i;
            var t = tiles[i];
            var button = Row(Preview(t), () => Guard(() => SelectCard(index)), index == _card);
            button.Height = 3 * _zoom * t.Height / (float)DashboardLayout.Rows - 4;
            button.Margin = new(2);
            button.BorderColor = Color.FromRgb(i == _card ? 0x075FABu : 0x9FB2C4u);
            button.ToolTipText = button.Text;
            Grid.SetColumn(button, t.X);
            Grid.SetRow(button, t.Y);
            Grid.SetColumnSpan(button, t.Width);
            Grid.SetRowSpan(button, t.Height);
            Drag(button, index, t);
            grid.Add(button);
        }
        Status = "操作台信息卡    示例数据预览    拖入、移动或在属性中调整绑定与大小，运行时显示在测量明细上方。";
        if (_card < 0 || _card >= tiles.Length) return;
        var selected = tiles[_card];
        var active = grid.Children.OfType<Button>().ElementAt(_card);
        var ids = Stations?.Stations ?? StationProfile.Legacy(Project.Operation.Order).Order().ToArray();
        var bindings = DashboardLayout.BindingsFor(ids).Append(selected.Field).Distinct().ToArray();
        var binding = Options(props, "字段绑定", bindings, selected.Field);
        var label = Field(props, "文字（留空使用字段名）", selected.Text);
        var width = Field(props, "宽度（3 至 12 格）", selected.Width.ToString());
        var height = Field(props, "高度（1 至 8 格）", selected.Height.ToString());
        Tile Draft() => selected with { Field = (string)binding.SelectedItem!, Text = label.Text };
        void Update() => active.ToolTipText = active.Text = Preview(Draft());
        label.Observe(TextBox.TextProperty, _ => Update());
        binding.SelectionChanged += (_, _) => Update();
        props.Add(Key("应用信息卡", () => Guard(() => Save(_card, Draft() with
        {
            Width = int.Parse(width.Text), Height = int.Parse(height.Text)
        }))), Row("删除信息卡", () => Guard(() =>
        {
            var remaining = tiles.Where((_, i) => i != _card).ToArray();
            _card = -1;
            Edit(Project with { Dashboard = remaining });
        })));
    }
}
