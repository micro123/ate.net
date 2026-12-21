using Ate.Controls;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate.Harmonics.Designer;

public sealed class HarmonicEditor : IDomainDesigner
{
    public DomainWorkspace? Workspace(IReadOnlyList<DomainSetting> settings)
    {
        var form=new Panel {Spacing=8};
        var values=new List<Func<DomainSetting>>();
        foreach(var setting in settings)
        {
            if(Create(setting.Node,setting.Input,setting.Value,()=>{}) is not {} field) continue;
            form.Add(new TextBlock {Text=setting.Path+" · 最高谐波阶次"},field.Content);
            values.Add(()=>setting with {Value=field.Read()});
        }
        return values.Count==0 ? null : new(form,()=>values.Select(f=>f()).ToArray());
    }

    public DomainEditor? Create(string node, string input, TestValue current, Action changed)
    {
        // Keep an invalid draft editable in the generic editor. Do not round its value just by opening it.
        if (node != "analysis" || input != "orders" || current.Kind != TestValueKind.Number ||
            current.Unit != "count" || current.Number is < 2 or > 32 || !double.IsInteger(current.Number)) return null;
        var order = new NumericUpDown
        {
            Minimum = 2, Maximum = 32, Step = 1, DecimalPlaces = 0, Value = (float)current.Number,
            AccessibleName = "最高阶次", ToolTipText = "包含基波，选择 2 至 32 阶"
        };
        order.ValueChanged += (_,_) => changed();
        return new(order, () => TestValue.Numeric(order.Value, "count"));
    }
}
