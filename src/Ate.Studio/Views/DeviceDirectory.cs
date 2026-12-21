using Ate.Controls;
using Ate.Devices;
using Ate.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Views;

// Search and the table header stay in place when the operator scrolls the catalogue.
internal sealed partial class DeviceDirectory : ContainerControl
{
    private readonly List<(Button Button, Grid Grid, string Search, string[] Modes)> _rows = [];
    private readonly Grid _header;
    private readonly TextBlock _empty;
    private readonly string[] _modes;
    private int _layout = -1;

    internal DeviceDirectory((DeviceDomain Domain, DeviceDriver Driver)[] devices, Action<DeviceDriver> configure)
    {
        InitializeLayout();
        _modes = devices.SelectMany(d => d.Domain.Transports).Distinct().ToArray();
        Transport.Items = ["全部传输", .._modes.Select(VisualDesk.TransportTitle)];
        Transport.SelectedIndex = 0;
        TextBlock Label(string text) => StudioUi.Text(text, 13, StudioUi.Muted, false);
        _header = Cells(new Border(), Label("设备 / 接口标识"), Label("可用操作"), Label("模拟传输"), Label("操作"));
        _header.RowSpec = "*";
        Header.Child = _header;
        foreach (var (domain, driver) in devices)
        {
            var id = domain.Contract.Identity.Id;
            var modes = string.Join(" / ", domain.Transports.Select(m => m == "memory" ? "内存帧" : m.ToUpperInvariant()));
            var actions = domain.Available(domain.DefaultLink).Select(m => m.Title).ToArray();
            string summary = string.Join("、", actions.Take(4));
            if (actions.Length >= 4 && summary.Length > 20)
                summary = string.Join("、", actions.Take(2)) + "\n" + string.Join("、", actions.Skip(2).Take(2));
            if (actions.Length > 4) summary += $" 等 {actions.Length} 项";
            var icon = domain == SimulationRuntime.Source ? "supply" : domain == SimulationRuntime.Load ? "load" :
                domain.Definition != null ? "scripts" : domain.TemplateName == "scope" ? "scope" : "instrument";
            var identity = Label(id);
            identity.ScrollOnOverflow = true;
            var title = StudioUi.Stack(2, StudioUi.Text(domain.Title, 15, StudioUi.Ink), identity);
            var action = StudioUi.Text("配置角色", 14, StudioUi.Accent, false);
            var grid = Cells(DesktopIcons.Create(icon, 20), title, StudioUi.Text(summary, 14), StudioUi.Text(modes, 13), action);
            grid.Padding = new(12, 8);
            var row = StudioUi.Link("配置角色 · " + domain.Title, () => configure(driver), grid);
            row.Name = "RolePick." + id;
            string detail = $"{domain.Title}   {id}\n{modes}\n{string.Join("、",actions)}";
            row.ToolTipText = detail;
            Items.Add(row);
            _rows.Add((row, grid, detail, domain.Transports));
        }
        _empty = StudioUi.Text(devices.Length == 0 ? "没有可用的设备接口。请在设备扩展中检查驱动授权。" :
            "没有匹配的设备，请更换关键词或重置筛选。", 15, StudioUi.Muted);
        _empty.Margin = new(16);
        Items.Add(_empty);
        Query.Observe(TextBox.TextProperty, _ => Filter());
        Query.KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Key != (int)Key.Escape || Query.PreeditText.Length != 0) return;
            e.Handled = true;
            Query.Text = "";
        };
        Transport.SelectionChanged += (_, _) => Filter();
        Reset.Click += (_, _) => { Query.Text = ""; Transport.SelectedIndex = 0; Query.Context?.TryFocus(Query); };
        Filter();
    }

    private static Grid Cells(params Control[] cells)
    {
        var grid = StudioUi.Columns("24,*,*,110,70", cells);
        grid.Padding = new(12,0);
        grid.RowSpec = "auto";
        foreach (var cell in cells)
        {
            cell.VerticalAlignment = Alignment.Center;
            if (cell is TextBlock { Wrap: false } label) label.ScrollOnOverflow = true;
        }
        return grid;
    }

    private void Filter()
    {
        var query = Query.Text.Trim();
        string? mode = Transport.SelectedIndex <= 0 ? null : _modes[Transport.SelectedIndex - 1];
        int count = 0;
        foreach (var (row, _, text, modes) in _rows)
        {
            row.Visible = (mode == null || modes.Contains(mode)) && text.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (row.Visible) row.NormalColor = count++ % 2 == 0 ? StudioUi.Paper : StudioUi.Soft;
        }
        _empty.Visible = count == 0;
        CountLabel.Text = $"{count} / {_rows.Count} 种设备";
        Reset.IsEnabled = Query.Text.Length != 0 || mode != null;
        Scroller.ScrollToTop();
    }

    protected override Size OnMeasure(Size available)
    {
        int layout = available.Width >= 750 ? 2 : available.Width >= 550 ? 1 : 0;
        if (layout != _layout)
        {
            _layout = layout;
            Filters.ColumnSpec = layout == 0 ? "32,*,104,50" : "36,*,140,62";
            Frame.Padding = layout == 0 ? new(6) : new(14,10);
            foreach (var grid in _rows.Select(r => r.Grid).Prepend(_header))
            {
                grid.ColumnSpec = layout switch
                {
                    2 => "24,1.15*,1.55*,110,70", 1 => "24,*,1.25*,0,70", _ => "24,*,0,0,70"
                };
                grid.Children[2].Visible = layout >= 1;
                grid.Children[3].Visible = layout >= 2;
            }
        }
        Help.Visible = available.Height > 320;
        return LayoutRoot.Measure(available);
    }
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));
}
