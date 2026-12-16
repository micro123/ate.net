using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private Spec? _spec;
    private void Specifications(Panel tools, ScrollViewer board, Panel props)
    {
        tools.Add(Row("+  新建规格", () => { _spec = null; Refresh(); }));
        tools.Add(Row("批量编辑", () => EditSpecs(board)), Row("型号矩阵", () => ShowMatrix(board)));
        WorkbookTools(tools, board);
        var list = new Panel { Padding = new(10), Spacing = 4 };
        board.Content = list;
        list.Add(Section("测试项    /    型号    /    下限 … 上限"));
        foreach (var spec in Project.Specs)
            list.Add(Row($"{spec.Name}     {(spec.Model == "" ? "通用" : spec.Model)}     {N(spec.Low)} … {N(spec.High)} {spec.Unit}",
                () => { _spec = spec; Refresh(); }, spec == _spec));
        var old = Project.Specs.FirstOrDefault(x => x == _spec);
        var name = Field(props, "测试项", old?.Name ?? "输出电压");
        var model = Field(props, "型号（留空通用）", old?.Model ?? Project.Model);
        var unit = Field(props, "单位", old?.Unit ?? "V");
        var low = Field(props, "下限", N(old?.Low ?? 4.95));
        var high = Field(props, "上限", N(old?.High ?? 5.05));
        Spec[] remaining = Project.Specs.Where(x => x != old).ToArray();
        props.Add(Key(old == null ? "添加规格" : "更新规格", () => Guard(() =>
        {
            var spec = new Spec(name.Text.Trim(), unit.Text.Trim(), Number(low), Number(high), model.Text.Trim());
            Edit(Project with { Specs = [..remaining, spec] });
            _spec = spec;
            Refresh();
        })));
        if (old != null) props.Add(Row("删除规格", () => Guard(() => Edit(Project with { Specs = remaining }))));
    }

    private static Grid SpecLine(string columns, IEnumerable<string> values)
    {
        var row = new Grid { ColumnSpec = columns, Height = 34 };
        foreach (string value in values)
        {
            var cell = new TextBlock { Text = value, Wrap = false, ScrollOnOverflow = true, ToolTipText = value,
                VerticalAlignment = Alignment.Center, Margin = new(5, 0) };
            Grid.SetColumn(cell, row.Children.Count);
            row.Add(cell);
        }
        return row;
    }

    private void EditSpecs(ScrollViewer board)
    {
        var list = new Panel { Padding = new(10), Spacing = 5 };
        var rows = new List<(Grid Row, TextBox[] Cells)>();
        const string columns = "1.6*,*,72,*,*,60";
        void Add(Spec? spec)
        {
            var grid = new Grid { ColumnSpec = columns, Height = 34 };
            string[] values = spec == null ? ["", "", "", "", ""] :
                [spec.Name, spec.Model, spec.Unit, N(spec.Low), N(spec.High)];
            var cells = values.Select(v => new TextBox { Text = v, Margin = new(2, 0) }).ToArray();
            var remove = Row("删除", () => grid.Visible = false);
            Grid.SetColumn(remove, 5);
            for (int i = 0; i < cells.Length; ++i) { Grid.SetColumn(cells[i], i); grid.Add(cells[i]); }
            grid.Add(remove);
            rows.Add((grid, cells));
            list.Add(grid);
        }
        var commands = new Grid { ColumnSpec = "*,*,*", Height = 34 };
        var apply = Key("应用整表", () => Guard(() =>
        {
            var specs = rows.Where(r => r.Row.Visible).Select(r => r.Cells).Select(c =>
                new Spec(c[0].Text.Trim(), c[2].Text.Trim(), Number(c[3]), Number(c[4]), c[1].Text.Trim())).ToArray();
            var next = Project with { Specs = specs };
            next.Validate();
            _spec = null;
            Edit(next);
        }));
        var cancel = Key("取消编辑", Refresh);
        Grid.SetColumn(apply, 1);
        Grid.SetColumn(cancel, 2);
        commands.Add(Key("增加一行", () => Add(null)), apply, cancel);
        list.Add(commands, SpecLine(columns, SpecWorkbook.Columns));
        foreach (var spec in Project.Specs) Add(spec);
        if (rows.Count == 0) Add(null);
        board.Content = list;
        Status = "批量编辑    型号留空表示通用。切换页面前请应用整表。";
    }

    private void ShowMatrix(ScrollViewer board)
    {
        string[] models = Project.Specs.Select(s => s.Model).Append(Project.Model).Where(s => s != "").Distinct().Order().ToArray();
        var list = new Panel { Padding = new(12), Spacing = 3, Width = 160 + 180 * (models.Length + 1) + 24 };
        string columns = "160," + string.Join(",", Enumerable.Repeat("180", models.Length + 1));
        list.Add(Section("型号矩阵    ·    继承表示采用通用限值"), SpecLine(columns, ["测试项", "通用", ..models]));
        foreach (var group in Project.Specs.GroupBy(s => s.Name))
        {
            var common = group.FirstOrDefault(s => s.Model == "");
            string Limits(string model)
            {
                var own = group.FirstOrDefault(s => s.Model == model);
                if ((own ?? common) is not { } spec) return "—";
                return (own == null ? "继承  " : "") + $"{N(spec.Low)} … {N(spec.High)} {spec.Unit}";
            }
            list.Add(SpecLine(columns, [group.Key, Limits(""), ..models.Select(Limits)]));
        }
        list.Add(Row("返回规格库", Refresh));
        board.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        board.Content = list;
    }
}
