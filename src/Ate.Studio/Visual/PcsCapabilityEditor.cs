using System.Globalization;
using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui;

namespace Ate;

public sealed partial class VisualDesk
{
    private static Func<Dictionary<string,double>?> CapabilityEditor(PcsPlan plan, string role, PcsInstrument? current, Border view)
    {
        var fields = plan.Capabilities(role);
        view.Visible = fields.Length > 0;
        if (fields.Length == 0) { view.Child = null; return () => null; }
        const string format = "2.1*,1.25*,1.1*,.8*";
        var table = new Panel { Spacing = 2 };
        var inputs = new Dictionary<string,Func<double?>>();
        table.Add(Section(role + "    ·    能力核对"), PcsBand(SpecLine(format,["能力","要求","登记值","核对"])));
        foreach (var f in fields)
        {
            double? previous = current?.Role == role ? current.Capability(f.Key) : null;
            var state = PcsCell("");
            void Show(double? v)
            {
                bool ok = f.Matches(v);
                state.Text = state.ToolTipText = v == null ? "未填" : ok ? "符合" : "待核对";
                state.Foreground = Color.FromRgb(ok ? 0x006D51u : 0x995100u);
            }
            Control control;
            if (f.Flag)
            {
                var box = PcsChoice(["待核实","已确认","不满足"], previous switch {1 => "已确认", 0 => "不满足", _ => "待核实"});
                double? Read() => box.SelectedIndex switch { 1 => 1, 2 => 0, _ => null };
                inputs.Add(f.Key,Read);
                box.SelectionChanged += (_,_) => Show(Read());
                control = box;
            }
            else
            {
                var box = new TextBox { Text = OptionalValue(previous), Height = 32 };
                inputs.Add(f.Key,() => OptionalNumber(box));
                box.Observe(TextBox.TextProperty,_ =>
                {
                    if (string.IsNullOrWhiteSpace(box.Text)) Show(null);
                    else Show(double.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var v) &&
                        f.Valid(v) ? v : double.NaN);
                });
                control = box;
            }
            Show(previous);
            table.Add(PcsLine(format,PcsCell(f.Label),PcsCell(f.Requirement),control,state));
        }
        table.Add(Hint("按校准记录或技术文件填写。请在右侧保存仪器，空白项保留待核对。"));
        view.Child = table;
        return () =>
        {
            var data = new Dictionary<string,double>();
            foreach (var (name,read) in inputs)
                if (read() is { } value) data.Add(name,value);
            return data.Count == 0 ? null : data;
        };
    }
}
