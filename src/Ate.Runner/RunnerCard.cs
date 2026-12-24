using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Runner;

public sealed partial class RunnerCard : ContainerControl
{
    private readonly RunnerModel _model;
    private readonly RunnerStation _station;
    private bool _showNote;
    private bool _tiles;
    private bool _duplicate;
    internal TextBox Input => SerialEditor;
    internal event Action<string>? Picked;

    internal RunnerCard(RunnerModel model, RunnerStation station)
    {
        InitializeLayout();
        _model = model;
        _station = station;
        NameLabel.Text = station.Id;
        SerialEditor.AccessibleName = $"工位 {station.Id} 产品编号";
        SerialEditor.GotFocus += (_, _) => _model.Select(_station.Id);
        SerialEditor.Observe(TextBox.TextProperty, e => station.Serial = e.NewValue);
        Refresh();
    }

    private void SelectStation()
    {
        if (_model.Select(_station.Id)) Picked?.Invoke(_station.Id);
    }

    internal void ShowDuplicate(bool duplicate, bool selected)
    {
        if (_duplicate == duplicate) return;
        _duplicate = duplicate;
        Refresh(selected);
    }

    internal void Layout(bool tiles, bool compact, int width, float height)
    {
        _showNote = height >= (tiles ? 110 : 64);
        _tiles = tiles;
        int edge = compact ? 6 : 12;
        bool tall = height >= (tiles ? 156 : 110);
        NameLabel.FontSize = _station.Id.Length == 1 ? tall ? 25 : 20 : compact ? 14 : 16;
        Tag.Height = tall ? 48 : compact ? 30 : 36;
        SerialText.FontSize = tall ? 22 : compact ? 16 : 19;
        Note.FontSize = tall ? 16 : 14;
        Result.FontSize = compact ? 14 : 16;
        StatusTag.Padding = new(compact ? 6 : 10, compact ? 3 : 5);
        Pick.Padding = new(edge, 0);
        Face.RowSpec = tiles ? compact ? "40,*" : "*,*" : "*";
        Face.ColumnSpec = tiles ? $"{width},*" : $"{width},*,auto";
        Face.ColumnSpacing = compact ? 6 : 10;
        Grid.SetColumn(StatusTag, tiles ? 1 : 2);
        Grid.SetRow(Description, tiles ? 1 : 0);
        Grid.SetColumn(Description, tiles ? 0 : 1);
        Grid.SetColumnSpan(Description, tiles ? 2 : 1);
        SerialEditor.VerticalAlignment = tiles ? Alignment.End : Alignment.Center;
        SerialEditor.Margin = tiles ? new(edge, 0, edge, Math.Max(2, (height - 88) * .25f))
            : new(edge + width + Face.ColumnSpacing, 0, compact ? 78 : 96, 0);
        Refresh();
    }

    internal void Refresh(bool? scoped = null)
    {
        if (SerialEditor.Text != _station.Serial) SerialEditor.Text = _station.Serial;
        var job = _station.Job;
        bool locked = job.Running || job.Finished;
        bool idleRecovery = _model.Bench.Recovering && !locked;
        SerialEditor.IsEnabled = job.CanEdit;
        SerialEditor.Visible = !locked && !idleRecovery;
        Description.Visible = locked || idleRecovery;
        bool selected = scoped ?? (_model.Independent && _model.Selected == _station.Id);
        Pick.NormalColor = selected ? RunnerTone.Active.Fill : Color.White;
        Pick.BorderColor = selected ? RunnerTone.Active.Ink : Color.FromRgb(0xD8E1EA);
        Tag.BackgroundColor = selected ? RunnerTone.Active.Ink : RunnerTone.Neutral.Fill;
        NameLabel.Foreground = selected ? Color.White : RunnerTone.Neutral.Ink;
        SerialText.Text = idleRecovery ? "无待交接记录" : _station.Serial;
        var result = _station.Result;
        string state = idleRecovery ? "空闲" : result?.Status ?? (locked || _station.State == "未接纳" ? _station.State :
            string.IsNullOrWhiteSpace(_station.Serial) ? "待录入" : job.NeedsCheck ? "待确认" : "已录入");
        if (_duplicate && job.CanEdit) state = "重号";
        var tone = RunnerTone.For(state);
        var caption = result != null && !idleRecovery ? result.Caption : state;
        Result.Text = job.ReceiptPending && _model.Independent ? caption + " · 待签收" : caption;
        Result.Foreground = tone.Ink;
        SerialEditor.ToolTipText = state == "重号" ? "该编号也在其他工位，请核对后重新录入。" : null;
        StatusTag.BackgroundColor = tone.Fill;
        string description = result switch
        {
            null => _station.Summary,
            { Coverage: not null, Status: "待复核", Diagnostic: "" } => $"{result.Rows.Length} 项读数",
            { Status: "合格" } => $"{result.Rows.Length} 项读数    ·    {result.Elapsed.TotalSeconds:F2} s",
            { Status: "超限", Rows: [var first, ..] } when first.Row.Status == "超限" =>
                _tiles ? $"{first.Row.Label}   {first.Row.Reading}" :
                    $"{first.Row.Label}   {first.Row.Reading}   {first.Deviation}".TrimEnd(),
            _ => ReviewLine.Reason(result)
        };
        Note.Text = description;
        Note.Visible = _showNote && description.Length > 0;
        Pick.ToolTipText = Pick.AccessibleName = $"工位 {_station.Id}  {_station.Serial}  {Result.Text}  {description}".TrimEnd();
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));
}
