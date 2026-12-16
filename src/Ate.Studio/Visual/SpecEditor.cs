using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private Spec? _spec;
    private void Specifications(Panel tools, ScrollViewer board, Panel props)
    {
        tools.Add(Row("+  新建规格", () => { _spec = null; Refresh(); }));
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
}
