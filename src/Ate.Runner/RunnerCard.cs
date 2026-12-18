using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Runner;

public sealed partial class RunnerCard : ContainerControl
{
    private readonly RunnerModel _model;
    private readonly RunnerStation _station;
    internal TextBox Input => SerialEditor;

    internal RunnerCard(RunnerModel model, RunnerStation station)
    {
        InitializeLayout();
        _model = model;
        _station = station;
        NameLabel.Text = Pick.Text = station.Id;
        NameLabel.ToolTipText = Pick.ToolTipText = "工位 " + station.Id;
        NameLabel.Visible = !model.Independent;
        Pick.Visible = model.Independent;
        Pick.Content = new TextBlock { Text = station.Id, ScrollOnOverflow = true, Wrap = false,
            FontSize = 16, VerticalAlignment = Alignment.Center };
        SerialEditor.AccessibleName = $"工位 {station.Id} 产品编号";
        SerialEditor.GotFocus += (_, _) => SelectStation();
        SerialEditor.Observe(TextBox.TextProperty, e => station.Serial = e.NewValue);
        Refresh();
    }

    private void SelectStation() => _model.Select(_station.Id);

    internal void Layout(bool tiles, bool compact, int width)
    {
        Note.Visible = tiles && !compact;
        Slot.RowSpec = tiles ? compact ? "44,*" : "*,58,*" : "*";
        Result.FontSize = _model.Single ? 14 : tiles && !compact ? 20 : 16;
        NameLabel.FontSize = width <= 44 ? 22 : 16;
        Slot.ColumnSpec = tiles ? $"{width},*" : _model.Single ? "28,*,112" : $"{width},*,120";
        Grid.SetColumn(Result, tiles ? 1 : 2);
        Grid.SetRow(SerialEditor, tiles ? 1 : 0);
        Grid.SetColumn(SerialEditor, tiles ? 0 : 1);
        Grid.SetColumnSpan(SerialEditor, tiles ? 2 : 1);
    }

    internal void Refresh()
    {
        if (SerialEditor.Text != _station.Serial) SerialEditor.Text = _station.Serial;
        SerialEditor.IsEnabled = !_station.Job.Running && !_station.Job.Finished;
        if (_model.Independent)
        {
            bool active = _model.Active == _station.Job;
            Pick.NormalColor = active ? Color.FromRgb(0x075FAB) : Color.White;
            Pick.HoverColor = active ? Color.FromRgb(0x075599) : Color.FromRgb(0xEAF3FA);
            Pick.PressedColor = active ? Color.FromRgb(0x06477F) : Color.FromRgb(0xD6E1E9);
            ((TextBlock)Pick.Content!).Foreground = active ? Color.White : Color.FromRgb(0x075FAB);
        }
        Result.Text = !_model.Independent || _station.Job.Running || _station.Job.Finished || _station.Serial == ""
            ? _station.State : _station.Job.NeedsCheck ? "待确认" : "就绪";
        if (_station.Job.ReceiptPending && _model.Independent) Result.Text = _station.State.Split(' ')[0] + " · 待签收";
        Note.ToolTipText = Note.Text = Result.ToolTipText = _station.Summary;
        Result.Foreground = Color.FromRgb(_station.State.Split(' ')[0] switch
        {
            "合格" => 0x116737u, "超限" or "异常" or "待复核" => 0xB12230u, "运行中" => 0x075FABu, _ => 0x364D64u
        });
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));
}
