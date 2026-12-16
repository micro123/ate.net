using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private int _channelIndex;

    private void ProductTools(Panel tools, ProductModels.Model model)
    {
        tools.Add(Section(model.Name + " · 测量与判定"));
        var scan = Row("添加扫描 · " + model.Unit, () => Guard(() =>
            Add(NewBlock(BlockKind.Sweep) with { Title = "扫描点", Unit = model.Unit, Values = model.Points })));
        scan.ToolTipText = model.Points + " " + model.Unit + "，可在属性中编辑";
        tools.Add(scan);
        var channels = ProductModels.Channels(model);
        var names = channels.Select(ch => model.Id == "Converter" ? $"负载 {N(ch)} A" : $"通道 {N(ch)}").ToArray();
        var channel = new ComboBox { Items = names, SelectedIndex = _channelIndex, Height = 32 };
        channel.SelectionChanged += (_, _) => { if (channel.SelectedIndex >= 0) _channelIndex = channel.SelectedIndex; };
        tools.Add(channel);
        foreach (var probe in model.Probes)
        {
            var button = Row(probe.Title, () => Guard(() =>
                InsertMeasurement(model, probe, channels[_channelIndex], names[_channelIndex])));
            button.ToolTipText = $"添加测量及判定    {N(probe.Low)} … {N(probe.High)} {probe.Unit}";
            tools.Add(button);
        }
    }

    private void InsertMeasurement(ProductModels.Model model, ProductModels.Probe probe, double channel, string label)
    {
        var nodes = Project.Blocks.ToList();
        int index = nodes.FindIndex(b => b.Id == Selected);
        var current = index < 0 ? null : nodes[index];
        string parent = current == null ? "" : current.Container ? current.Id : current.Parent;
        var scope = parent;
        while (scope != "")
        {
            var ancestor = nodes.Single(b => b.Id == scope);
            if (ancestor.Kind == BlockKind.Sweep && ancestor.Unit == model.Unit) break;
            scope = ancestor.Parent;
        }
        if (scope == "") throw new InvalidDataException($"请先添加或选中 {model.Unit} 扫描范围内的步骤");
        var read = NewBlock(BlockKind.Probe) with
        {
            Title = probe.Title, Values = probe.Title, Parent = parent, Input = scope, Value = channel, Unit = probe.Unit
        };
        var check = NewBlock(BlockKind.Check, read.Id) with
        {
            Title = label + " " + probe.Title, Parent = parent, Input = read.Id, Unit = probe.Unit,
            Low = probe.Low, High = probe.High
        };
        nodes.InsertRange(index + 1, [read, check]);
        _collapsed.Remove(parent);
        Edit(Project with { Blocks = [..nodes] }, check.Id);
    }
}
