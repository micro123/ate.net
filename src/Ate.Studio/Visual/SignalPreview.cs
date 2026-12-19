using Ate.Visual;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private Action<Block?>? SignalPreview(Panel panel, Block selected)
    {
        if (Page != "数据流" || !selected.Wave && !Signals.WaveInput(selected.Kind)) return null;
        var caption = Section("");
        var scope = new WaveformView { Height = 160 };
        panel.Add(caption, scope);
        void Show(Block? node)
        {
            try { Render(node); }
            catch (InvalidDataException error) { scope.Visible = false; caption.Text = error.Message; }
        }
        void Render(Block? node)
        {
            if (node == null || Signals.Preview(Project, node) is not { } samples)
            {
                scope.Visible = false;
                caption.Text = node == null ? "参数无效，预览已暂停" :
                    node.Kind == BlockKind.Device || Project.Blocks.Any(b => b.Id == node.Input && b.Kind == BlockKind.Device)
                    ? "设备波形在运行时采集，可在原始输出和历史记录中查看。" : "请启用节点并连接波形源";
                return;
            }
            scope.Visible = true;
            scope.Data = new([new ChartSeries("wave", "预览",
                new SampledData(samples.Values, samples.StartMs, samples.PeriodMs), samples.Unit)], "ms");
            scope.ActiveSeriesId = "wave";
            scope.FitChannel("wave");
            caption.Text = node.Wave ? $"预览    峰峰值 {Signals.Measure(BlockKind.Span, samples):G6} {samples.Unit}"
                : $"预览    {Label(node.Kind)} {Signals.Measure(node.Kind, samples):G6} {node.Unit}";
        }
        Show(selected);
        return Show;
    }
}
