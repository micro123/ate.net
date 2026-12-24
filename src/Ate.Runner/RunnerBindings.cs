using Ate.Controls;
using Ate.Desktop;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Runner;

public sealed partial class RunnerBindings : IDisposable
{
    private readonly GuiWindow _window;
    private readonly RunnerWindow _view;
    private readonly RunnerModel _model;
    private readonly IDisposable _resize, _viewport;
    private Grid _slots = new();
    private ScrollViewer StationScroll => _view.Find<ScrollViewer>("StationScroll");
    private readonly Dictionary<string, RunnerCard> _slotsById = [];
    internal IReadOnlyDictionary<string, RunnerCard> Cards => _slotsById;
    internal TextBox Input(string id) => _slotsById[id].Input;
    private readonly Image _monitorIcon, _pageIcon;
    private bool? _compact;

    private readonly RemotePanel? _remote;
    public RunnerBindings(GuiWindow window, RunnerWindow view) : this(window, view, null) { }

    internal RunnerBindings(GuiWindow window, RunnerWindow view, RunnerHost? host)
    {
        _window = window;
        _view = view;
        _model = view.ViewModel;
        var bar = view.Find<WindowTitleBar>("Chrome");
        foreach (var button in bar.Children.OfType<Button>()) button.Foreground = bar.Foreground;
        view.Find<Border>("Logo").Child = DesktopIcons.Create("runner", 32);
        Image Command(string key, string icon) => DesktopIcons.Command(view, key, icon, size: 22, spacing: 6);
        Command("BrowseKey", "open");
        Command("SettingsKey", "station");
        var environment = view.Find<Button>("EnvironmentKey");
        DesktopIcons.Attach(environment, "instrument", 20);
        environment.Click += (_, _) => ConfigureEnvironment();
        _model.ConfirmReplacement = ConfirmReplacement;
        view.Find<Button>("SettingsKey").Click += (_, _) => ConfirmReplacement(Configure);
        Command("ReportKey", "report");
        _monitorIcon = Command("MonitorKey", "monitor");
        _pageIcon = Command("PageKey", "dashboard");
        Command("StopKey", "stop");
        Command("ReceiptKey", "inspection");
        Command("NextKey", "step");
        Command("ConfirmKey", "check");
        Command("StartKey", "play");
        if (host != null)
            _remote = new RemotePanel(host, view, window);
        _model.LayoutChanged += Apply;
        _model.PropertyChanged += UpdateVerdict;
        _model.EditingDone += Dismiss;
        SetupReview();
        SetupMonitor();
        _model.Reading += ObservePage;
        _model.JobChanged += UpdateStations;
        _model.Starting += StartObservation;
        _model.Cleared += ClearObservation;
        window.VirtualKeyboard.BindLayout(SerialKeyboard());
        window.VirtualKeyboard.ConfigureOnEdit(window, VirtualKeyboardActivation.OnTouchEdit,
            options: new(Presentation: VirtualKeyboardPresentation.Overlay) { AllowWithHardwareKeyboard = true });
        _resize = view.Root.Observe(Control.BoundsProperty, _ => Resize());
        _viewport = StationScroll.Observe(Control.BoundsProperty, _ => FitStations());
        Resize();
        Apply();
    }

    // Three rows leave a visible editor even at 800 x 480. Keys keep SimpleSharp's minimum target.
    private static VirtualKeyboardLayout SerialKeyboard()
    {
        static IEnumerable<VirtualKey> Keys(string values) => values.Select(c => new VirtualKey("input-" + c,
            c.ToString(), Text:c.ToString(), Shifted:char.IsLetter(c) ? char.ToLowerInvariant(c).ToString() : null, CapsSensitive:char.IsLetter(c)));
        return new("serial", [new("serial", [
            [.. Keys("QWERTYUIOP789"), new("back", "退格", Edit:VirtualKeyAction.Backspace, Repeat:true)],
            [.. Keys("ASDFGHJKL-456"), new("all", "全选", Edit:VirtualKeyAction.SelectAll)],
            [.. Keys("ZXCVBNM_,0123"), new("case", "Aa", Edit:VirtualKeyAction.Caps), new("close", "收起", Edit:VirtualKeyAction.Hide)]
        ])]);
    }

    private void UpdateVerdict(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
    {
        if (change.PropertyName == nameof(RunnerModel.Monitoring))
            _monitorIcon.Bitmap = DesktopIcons.Bitmap(_model.Monitoring ? "home" : "monitor");
        if (change.PropertyName == nameof(RunnerModel.Viewing))
            _pageIcon.Bitmap = DesktopIcons.Bitmap(_model.Viewing ? "home" : "dashboard");
        UpdateMonitor(change.PropertyName);
        UpdatePages(change.PropertyName);
        if (change.PropertyName == nameof(RunnerModel.Finished)) BindResults();
    }

    private void UpdateStations(RunnerJob job)
    {
        UpdateEnvironment();
        if (job.Finished && !job.Running) ClearObservation(job);
        if (_model.Independent && _lastSelected != _model.Selected)
        {
            if (_lastSelected != null && _slotsById.TryGetValue(_lastSelected, out var previous)) previous.Refresh();
            _lastSelected = _model.Selected;
            if (_lastSelected != null) _slotsById[_lastSelected].Refresh();
        }
        foreach (var station in job.Stations) RefreshCard(station.Id);
        UpdateSummary();
        if (job == _model.Active) UpdateReview();
        UpdateCards();
    }
    private string? _lastSelected;

    private void ConfirmReplacement(Action replace)
    {
        if (!_model.CanChange) return;
        if (!_model.Bench.Occupied) { replace(); return; }
        var revision = _model.Bench.Revision;
        var dialog = new ContentDialog
        {
            Title = "替换当前运行包或工位配置？",
            Content = new TextBlock { Text = "替换会放弃全部工位的准备信息，并为已签收或无需签收的产品办理换件。", Wrap = true },
            PrimaryButtonText = "继续", SecondaryButtonText = "取消", PreferredSize = new(460, 200)
        };
        _ = dialog.ShowOverlayAsync(_window).ContinueWith(done => _window.Application.Dispatcher.TryPost(() =>
        {
            if (!_window.IsClosed && _model.CanChange && revision == _model.Bench.Revision &&
                done.IsCompletedSuccessfully && done.Result == ContentDialogResult.Primary) replace();
        }));
    }

    private void Configure()
    {
        if (!_model.CanChange) return;
        Dismiss();
        var host = _view.Find<Border>("StationSettings");
        host.Child = new StationEditor(_model.Package?.Stations, _model.Profile, _model.ChooseStations,
            profile => _model.Package?.WithStations(profile), _model.Configure, () => Settings(false));
        Settings(true);
    }

    internal EnvironmentEditor? InstrumentsEditor { get; private set; }

    private void UpdateEnvironment()
    {
        _view.Find<TextBlock>("SourceMode").Text = _model.SourceLabel;
        var key = _view.Find<Button>("EnvironmentKey");
        key.Visible = _model.Package?.Visual is { HasInspectionPlan:false } visual &&
            (visual.DeviceRoles != null || visual.Program != null || visual.Blocks.Any(b => b.Kind == BlockKind.Group));
        key.IsEnabled = _model.CanBind && !_model.Bench.Configuring && !_view.Find<Border>("RemoteHost").Visible;
    }

    private void Settings(bool editing)
    {
        var host = _view.Find<Border>("StationSettings");
        if (!editing)
        {
            Dismiss();
            InstrumentsEditor?.Cancel();
            InstrumentsEditor = null;
            host.Child = null;
        }
        _view.Find<Grid>("PackageBar").IsEnabled = _view.Find<Grid>("Body").IsEnabled =
            _view.Find<Grid>("Actions").IsEnabled = !editing;
        _model.Bench.SetConfiguring(editing);
        host.Visible = editing;
        _view.Find<Button>("RemoteKey").IsEnabled = !editing;
        UpdateEnvironment();
    }

    private void ConfigureEnvironment()
    {
        if (!_model.CanBind || _model.Bench.Configuring || _view.Find<Border>("RemoteHost").Visible) return;
        Dismiss();
        var job = _model.Active!;
        bool single = job.Stations.Length == 1;
        var editor = InstrumentsEditor = new EnvironmentEditor(_model.Package!.Visual!, _model.TargetStation,
            _model.Target, target =>
            {
                if (_model.Active != job || !_model.CanBind) return;
                if (target?.Selection.Local is LocalInstruments local)
                    local.Notify = message => _window.Application.Dispatcher.TryPost(() =>
                    {
                        if (_window.IsClosed || !job.Running || !_model.Bench.Jobs.Contains(job)) return;
                        job.Status = message;
                        _model.Bench.Notify(job);
                    });
                _model.SetTarget(target);
                Settings(false);
            }, single);
        var title = new TextBlock
        {
            Text = single ? "测试环境    /    工位 " + _model.TargetStation :
                "整批测试    /    实测请先在「工位与仪器」选择单工位或独立模式",
            VerticalAlignment = Alignment.Center, FontSize = 17, Wrap = true
        };
        var cancel = new Button { Text = "取消", Height = 40, Name = "CancelEnvironment" };
        cancel.Click += (_, _) => Settings(false);
        var form = new ScrollViewer { Content = editor, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var layout = new Grid { RowSpec = "auto,*", ColumnSpec = "*,100", RowSpacing = 12, Padding = new(20,12) };
        Grid.SetColumn(cancel,1);
        Grid.SetRow(form,1);
        Grid.SetColumnSpan(form,2);
        layout.Add(title,cancel,form);
        _view.Find<Border>("StationSettings").Child = layout;
        Settings(true);
    }

    private void Dismiss() => _window.VirtualKeyboard.Hide();

    private void Resize()
    {
        bool compact = _window.ClientSize.Width < 940 || _window.ClientSize.Height < 600;
        if (_compact == compact) return;
        _compact = compact;
        SizeRows();
        _view.Find<Grid>("Actions").ColumnSpec = compact ? "114,136,auto,*,114,176" : "142,150,auto,*,144,220";
        _view.Find<Grid>("Actions").Margin = compact ? new(10, 8) : new(16, 10);
        _view.Find<Grid>("Actions").ColumnSpacing = compact ? 8 : 10;
        _view.Find<Grid>("PackageBar").ColumnSpec = compact ? "*,auto,124,136" : "*,auto,140,156";
        _view.Find<Grid>("PackageIdentity").Margin = new(compact ? 10 : 18, 0, 0, 0);
        _view.Find<Grid>("Body").Margin = compact ? new(8, 8, 8, 0) : new(16, 14, 16, 0);
        _view.Find<Grid>("Body").ColumnSpacing = compact ? 8 : 14;
        _view.Find<Grid>("DetailHeader").Margin = compact ? new(8, 0, 4, 0) : new(14, 0, 10, 0);
        _view.Find<Grid>("DetailHeader").ColumnSpacing = compact ? 4 : 8;
        _view.Find<TextBlock>("Heading").FontSize = compact ? 16 : 19;
        _view.Find<TextBlock>("PackageName").FontSize = compact ? 18 : 21;
        _view.Find<Grid>("DetailPanel").RowSpec = compact ? "48,1,auto,auto,*" : "54,1,auto,auto,*";
        _view.Find<Border>("SelectionBand").Padding = compact ? new(8, 3) : new(12, 7);
        UpdateSummary();
        FitReview();
        SizeDashboard();
        if (HasReview) ReviewHeader();
        LayoutStations();
    }

    private void SizeRows() => ((Grid)_view.Root).RowSpec = _model.Viewing
        ? "46,64,*,34,60" : _compact == true ? "46,60,*,36,62" :
            Cards.Count > 4 ? "50,66,*,36,64" : "50,78,*,44,76";

    private readonly List<(Tile Tile, TextBlock View)> _cards = [];
    private IDisposable? _tableBinding;

    private void BindResults()
    {
        _tableBinding?.Dispose();
        _tableBinding = null;
        var host = _view.Find<Border>("ResultTable");
        host.Child = null;
        var rows = _model.PcsRows;
        host.Visible = rows.Length > 0;
        _view.Find<ScrollViewer>("LegacyDetails").Visible = !host.Visible;
        if (!host.Visible) return;
        var table = new DataGrid<int>
        {
            ItemHeight = 32, HeaderHeight = 30, AlternatingRowBackground = Color.FromRgb(0xF5F8FB)
        };
        void Columns(float width)
        {
            float extra = Math.Max(0, width - 414);
            table.ColumnDefinitions = [new("state", "状态", 76), new("item", "测量项目", 218 + extra * .6f),
                new("value", "读数", 102 + extra * .4f)];
        }
        Columns(0);
        table.Observe(Control.BoundsProperty, c =>
        {
            if (c.NewValue.Width != c.OldValue.Width) Columns(c.NewValue.Width);
        });
        void Display(DataGridRow row, int index)
        {
            var r = rows[index];
            var state = (TextBlock)row.Children[0];
            state.Foreground = Color.FromRgb(r.Status switch
            {
                "超限" => 0xB12230u, "待复核" => 0x975000u, "合格" => 0x116737u, _ => 0x4C6178u
            });
            state.Text = r.Status;
            var name = (TextBlock)row.Children[1];
            var value = (TextBlock)row.Children[2];
            name.ToolTipText = name.Text = r.Label;
            value.ToolTipText = value.Text = r.Reading;
        }
        _tableBinding = table.Connect(Enumerable.Range(0, rows.Length), i => i, i =>
        {
            var row = new DataGridRow();
            for (int k = 0; k < 3; k++) row.Add(new TextBlock { Wrap = false, ScrollOnOverflow = true,
                FontSize = 14, VerticalAlignment = Alignment.Center });
            Display(row, i);
            return row;
        }, (row, i) => Display((DataGridRow)row, i));
        var title = new TextBlock { Wrap = false, ScrollOnOverflow = true, FontSize = 14, VerticalAlignment = Alignment.Center };
        var rule = new TextBlock { Wrap = false, ScrollOnOverflow = true, FontSize = 14, VerticalAlignment = Alignment.Center };
        void Select(int index)
        {
            if ((uint)index >= rows.Length) return;
            var row = rows[index];
            title.ToolTipText = title.Text = $"{index + 1} / {rows.Length}   {row.Label}   {row.Reading}";
            rule.ToolTipText = rule.Text = row.Rule;
        }
        table.SelectionChanged += (_, _) => Select(table.SelectedIndex);
        table.SelectedKey = 0;
        Select(0);
        var grid = new Grid { RowSpec = "*,24,24" };
        Grid.SetRow(title, 1);
        Grid.SetRow(rule, 2);
        grid.Add(table);
        grid.Add(title);
        grid.Add(rule);
        host.Child = grid;
    }

    private void UpdateCards()
    {
        foreach (var (tile, view) in _cards)
            view.ToolTipText = view.Text = DashboardLayout.Display(tile, _model.Selected!, id =>
            {
                if (!_slotsById.ContainsKey(id)) return ("", "—", "");
                var s = _model[id];
                return (s.Serial, s.State, s.Summary);
            });
    }

    private void BindCards()
    {
        var host = _view.Find<Border>("Dashboard");
        var single = _view.Find<ScrollViewer>("PcsTiles");
        _cards.Clear();
        host.Child = null;
        single.Content = null;
        bool visible = _model.Package?.Visual?.Dashboard.Length > 0;
        host.Visible = visible && !_model.Single;
        _view.Find<ScrollViewer>("DashboardScroll").Visible = host.Visible;
        single.Visible = visible && _model.Single;
        if (!visible) return;
        var tiles = _model.Package!.Visual!.Dashboard;
        int rows = tiles.Max(t => t.Y + t.Height);
        var grid = new Grid
        {
            Height = rows * 36, RowSpec = string.Join(",", Enumerable.Repeat("*", rows)),
            ColumnSpec = string.Join(",", Enumerable.Repeat("*", DashboardLayout.Columns))
        };
        foreach (var tile in tiles)
        {
            var value = new TextBlock { Wrap = false, FontSize = 14, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center };
            var card = new Border { Margin = new(2), Padding = new(3), Child = value,
                BackgroundColor = Color.FromRgb(0xE7F1FA) };
            Grid.SetColumn(card, tile.X);
            Grid.SetRow(card, tile.Y);
            Grid.SetColumnSpan(card, tile.Width);
            Grid.SetRowSpan(card, tile.Height);
            grid.Add(card);
            _cards.Add((tile, value));
        }
        if (_model.Single) single.Content = grid;
        else host.Child = grid;
        SizeDashboard();
        UpdateCards();
    }

    private void SizeDashboard()
    {
        var dashboard = _view.Find<ScrollViewer>("DashboardScroll");
        if (dashboard.Visible && _view.Find<Border>("Dashboard").Child is Grid { Height: { } height })
            dashboard.Height = Math.Min(height, _compact == true ? 36 : 108);
    }

    private void Apply()
    {
        _books.Clear();
        _pageObservers.Clear();
        foreach (var slot in Cards.Values) Detach(slot);
        _slotsById.Clear();
        _lastSelected = _model.Selected;
        _slots = new() { RowSpacing = 8, ColumnSpacing = 8 };
        foreach (var id in _model.ScanOrder)
        {
            var slot = new RunnerCard(_model, _model[id]);
            slot.Input.KeyDown += Next;
            slot.Picked += PickStation;
            _slotsById.Add(id, slot);
            _slots.Add(slot);
        }
        SizeRows();
        LayoutStations();
        StationScroll.Content = _slots;
        UpdateEnvironment();
        _view.Find<TextBlock>("PcsProfile").Visible = _model.Single;
        BindCards();
        BindPlan();
        BindResults();
        UpdateSummary();
        UpdateReview(reset: true);
    }

    private void LayoutStations()
    {
        bool compact = _compact == true;
        _view.Find<Grid>("Body").ColumnSpec = _model.Single ? compact ? "304,*" : "2*,3*" :
            compact ? "4*,5*" : "5*,7*";
        var dense = compact || Cards.Count > 4;
        _view.Find<Grid>("StationPanel").RowSpec = dense ? "40,1,*" : "54,1,*";
        _view.Find<Grid>("StationHeader").Margin = dense ? new(8, 0) : new(14, 0);
        _view.Find<TextBlock>("SerialLabel").FontSize = dense ? 16 : 19;
        var area = _view.Find<Grid>("StationArea");
        area.Margin = dense ? new(6, 5) : new(10, 8);
        area.RowSpec = _model.Single ? "56,auto,*" : "*,0,0";
        area.RowSpacing = _model.Single ? 8 : 0;
        _rowCount = 0;
        if (Cards.Count == 0) return;
        bool tiles = _model.Operation.Layout == "tiles" && Cards.Count > 1;
        int columns = tiles ? 2 : 1;
        int rows = (Cards.Count + columns - 1) / columns;
        _tagWidth = Math.Clamp(Cards.Keys.Max(id => id.Length) * 11 + 14, compact ? 42 : 48, tiles ? 84 : compact ? 92 : 136);
        _slots.ColumnSpec = tiles ? "*,*" : "*";
        _slots.RowSpec = string.Join(",", Enumerable.Repeat("*", rows));
        _rowCount = rows;
        _tiles = tiles;
        _lastRowHeight = 0;
        int i = 0;
        foreach (var id in _model.ScanOrder)
        {
            var slot = _slotsById[id];
            Grid.SetRow(slot, i / columns);
            Grid.SetColumn(slot, i % columns);
            i++;
        }
        FitStations();
    }

    private int _rowCount, _tagWidth;
    private float _lastRowHeight;
    private bool _tiles;

    private void FitStations()
    {
        var area = StationScroll;
        if (_rowCount == 0) return;
        bool compact = _compact == true;
        float min = _tiles ? 88 : 44;
        float max = _tiles ? 380 : _model.Single ? 56 : 190;
        float room = area.Bounds.Height - _rowCount * min;
        float gap = _rowCount > 1 ? MathF.Floor(room / (_rowCount - 1)) : 0;
        _slots.RowSpacing = gap >= 2 ? Math.Min(gap, compact ? 6 : 8) : 4;
        float gaps = (_rowCount - 1) * _slots.RowSpacing;
        float row = Math.Clamp(MathF.Floor((area.Bounds.Height - gaps) / _rowCount), min, max);
        float height = row * _rowCount + gaps;
        _slots.Height = height;
        _slots.VerticalAlignment = Alignment.Start;
        area.VerticalScrollBarVisibility = height > area.Bounds.Height ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
        if (row == _lastRowHeight) return;
        _lastRowHeight = row;
        foreach (var slot in Cards.Values) slot.Layout(_tiles, compact, _tagWidth, row);
        HighlightScope();
    }

    private void Detach(RunnerCard slot)
    {
        slot.Input.KeyDown -= Next;
        slot.Picked -= PickStation;
    }

    private void Next(object? sender, KeyEventArgs key)
    {
        if (!key.IsDown || key.Key != (int)Key.Enter || sender is not TextBox input || !input.IsEnabled) return;
        key.Handled = true;
        if (string.IsNullOrWhiteSpace(input.Text)) return;
        Dismiss();
        // Scanner Enter never confirms, starts or switches to a different independent job.
        if (_model.Independent) return;
        var order = _model.ScanOrder;
        int index = Array.FindIndex(order, id => Input(id) == input);
        if (index < 0 || index + 1 == order.Length) return;
        var next = Input(order[index + 1]);
        StationScroll.BringIntoView(next);
        _window.Context.TryFocus(next);
    }

    public void Dispose()
    {
        InstrumentsEditor?.Cancel();
        _model.Reading -= OnReading;
        _model.Reading -= ObservePage;
        _pageObservers.Clear();
        _pageGeneration++;
        if (!_window.IsClosed) Deck.Clear();
        _channelRequest?.Cancel();
        _remote?.Detach();
        _resize.Dispose();
        _viewport.Dispose();
        _tableBinding?.Dispose();
        DisposeReview();
        _model.ConfirmReplacement = null;
        _model.LayoutChanged -= Apply;
        _model.PropertyChanged -= UpdateVerdict;
        _model.EditingDone -= Dismiss;
        // The window owns the mounted component and may have already disposed its name scope.
        _model.JobChanged -= UpdateStations;
        _model.Starting -= StartObservation;
        _model.Cleared -= ClearObservation;
        foreach (var slot in Cards.Values) Detach(slot);
        if (!_window.IsClosed) _window.VirtualKeyboard.ConfigureOnEdit(_window, false);
    }
}
