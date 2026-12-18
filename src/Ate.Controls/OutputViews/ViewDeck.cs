using Ate.Outputs;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;
using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

// Shared, read-only page navigator. The header is always derived from the full host result.
public sealed partial class ViewDeck : ContainerControl
{
    private ViewPage[] _pages = [];
    private OutputPort[] _ports = [];
    private string _order = "";
    private string[] _stations = [];
    private bool _compactOverview;
    private bool _openQueued;
    private bool _binding, _live, _locating;
    private string _error = "";
    private OutputFrame _frame = new(Guid.Empty,[]);
    private OutputFrame? _paused;
    private (string Instance,Guid Invocation,string Title)[] _calls = [];
    private (string Id,OutputNotice Notice)? _notice;
    public OutputCanvas? Canvas { get; private set; }
    public string CurrentStation => _stations.ElementAtOrDefault(Stations.SelectedIndex) ?? "";
    public bool Frozen => _paused != null;
    public string Conclusion => Decision.Text + "  " + Reason.Text;

    public ViewDeck()
    {
        InitializeLayout();
        Area.Observe(BoundsProperty,_ => Fit());
        Pages.SelectionChanged += (_,_) =>
        {
            if (_binding) return;
            ScheduleOpen();
        };
        Stations.SelectionChanged += (_,_) =>
        {
            if (_binding) return;
            if (OverviewChanged())
                ScheduleOpen();
            else Refresh(true);
        };
        Calls.SelectionChanged += (_,_) => { if (!_binding) ChooseCall(); };
        Locate.Visible = Freeze.Visible = false;
    }
    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));

    public void Clear()
    {
        Canvas?.Dispose();
        Area.Content = null;
        Canvas = null;
        _paused = null;
        _pinned = null;
        _frame = new(Guid.Empty,[]);
        _pages = [];
        _openQueued = false;
        _ports = [];
        _stations = [];
        _calls = [];
        _locating = false;
        _notice = null;
        _error = "";
        _live = false;
        Reason.Text = Decision.Text = "";
        _binding = true;
        try { Pages.Items = Stations.Items = Calls.Items = Array.Empty<string>(); }
        finally { _binding = false; }
    }

    public void Configure(ViewPage[] pages,OutputPort[] ports,string order,string? historicalStation = null,
        string[]? actualStations = null)
    {
        Clear();
        ViewPage.RequireValid(pages,ports,order);
        _pages = pages;
        _ports = ports;
        _order = order;
        _stations = historicalStation == null ? actualStations ?? order.Select(c => c.ToString()).ToArray() : [historicalStation];
        _binding = true;
        try
        {
            Pages.Items = pages.Select(p => p.Name).ToArray();
            Pages.SelectedIndex = 0;
            Stations.Items = _stations.Select(s => "工位 " + s).ToArray();
            Stations.SelectedIndex = 0;
            Stations.IsEnabled = _stations.Length > 1;
        }
        finally { _binding = false; }
        Open();
    }

    private bool OverviewChanged() => Canvas != null && (uint)Pages.SelectedIndex < _pages.Length &&
        !ViewExamples.Overview(_pages[Pages.SelectedIndex], _stations, CurrentStation, compact:_compactOverview)
            .Views.SequenceEqual(Canvas.Page.Views);

    // Building a grid of output views inside a ComboBox change transaction would
    // count every child property against the notification feedback limit.
    private void ScheduleOpen()
    {
        if (_openQueued) return;
        if (Dispatcher is not { } ui) { Open(); return; }
        var pages = _pages;
        _openQueued = ui.TryPost(() =>
        {
            if (pages != _pages) return;
            _openQueued = false;
            Open();
        });
    }

    private void Open()
    {
        if ((uint)Pages.SelectedIndex >= _pages.Length) return;
        Canvas?.Dispose();
        var original = _pages[Pages.SelectedIndex];
        _compactOverview = Area.Bounds.Height is > 0 and < 448;
        Canvas = new(original, _ports, _order, _stations, CurrentStation, compact:_compactOverview);
        var page = Canvas.Page;
        Area.Content = Canvas;
        Area.VerticalOffset = Area.HorizontalOffset = 0;
        Canvas.Activated += id =>
        {
            var source = page.Views.Single(v => v.Id == id).Binding.Source;
            int detail = Array.FindIndex(_pages,p => p.Views.Any(v => v.Binding.Source.Station == "" &&
                v.Binding.Source.Instance == source.Instance));
            int station = Array.IndexOf(_stations,source.Station);
            if (station < 0 || detail < 0 || _pages[detail] == original) return;
            Dispatcher?.TryPost(() =>
            {
                if (Canvas?.Page != page) return;
                Stations.SelectedIndex = station;
                Pages.SelectedIndex = detail;
            });
        };
        Fit();
        Refresh(true);
    }

    private void Fit()
    {
        if (Canvas == null) return;
        Canvas.Width = Math.Max(750,Area.Bounds.Width - 18);
        bool compact = Area.Bounds.Height is > 0 and < 448;
        if (_compactOverview != compact)
        {
            _compactOverview = compact;
            if (OverviewChanged()) ScheduleOpen();
        }
        bool single = Canvas.Page.Views is [{ Bounds:{ Width:12,Height:8 } }];
        bool twoRows = Canvas.Page.Id == "overview" && Canvas.Page.Views.All(v => v.Bounds.Height >= 4);
        Canvas.Height = Math.Max(single ? 204 : twoRows ? 224 : 448, Area.Bounds.Height - 2);
    }

    public void Show(OutputFrame frame,bool live = false,string error = "")
    {
        bool changed = _frame.Batch != frame.Batch;
        if (changed) _paused = null;
        _frame = frame;
        _live = live;
        _error = error;
        Refresh(changed);
    }

    private void Pause()
    {
        _paused = Frozen ? null : _frame;
        Refresh(true);
    }

    private void Refresh(bool reset)
    {
        if (Canvas == null || CurrentStation == "") return;
        var shown = _paused ?? _frame;
        if (_locating && _notice is { } old && Canvas.Page.Views.Any(v => v.Id == old.Id))
            Canvas.Locate(old.Id,null);
        _locating = false;
        Canvas.Show(shown,CurrentStation);
        var call = reset ? default : _calls.ElementAtOrDefault(Calls.SelectedIndex-1);
        var sources = Canvas.Page.Views.Select(v => v.Binding.Source).Where(a => a.Instance != OutputCatalog.Run &&
            a.At(CurrentStation) == CurrentStation).DistinctBy(a => a.Instance);
        _calls = sources.SelectMany(a =>
        {
            var calls = shown.Calls(a,CurrentStation).DistinctBy(c => c.Identity.Invocation).Reverse().ToArray();
            string title = _ports.First(p => p.Instance == a.Instance && p.Output == a.Output).Title;
            return calls.Length <= 1 ? [] : calls.Select((s,i) =>
                (a.Instance,s.Identity.Invocation,$"{title}   {i+1} / {calls.Length}"));
        }).ToArray();
        _binding = true;
        try
        {
            Calls.Items = new[] { "最新完成" }.Concat(_calls.Select(c => c.Title)).ToArray();
            Calls.SelectedIndex = 1 + Array.FindIndex(_calls,c => c.Invocation == call.Invocation);
            Calls.IsEnabled = _calls.Length > 0;
        }
        finally { _binding = false; }
        Freeze.Visible = Frozen || _live;
        Freeze.Text = Frozen ? _live ? "继续显示" : "显示结果" : "冻结显示";
        if (reset) ChooseCall();
        else Header();
    }

    private string? _pinned;
    private void ChooseCall()
    {
        if (_pinned != null) Canvas?.Pin(_pinned,null);
        _pinned = null;
        if (Calls.SelectedIndex > 0 && Calls.SelectedIndex <= _calls.Length)
        {
            var call = _calls[Calls.SelectedIndex-1];
            Canvas?.Pin(_pinned = call.Instance,call.Invocation);
        }
        Header();
    }

    private void Header()
    {
        var run = _frame.Snapshots.FirstOrDefault(s => s.Identity.Station == CurrentStation &&
            s.Identity.Instance == OutputCatalog.Run && s.Identity.Output == "verdict");
        var verdict = run?.Root.HasValue == true ? run.Verdict : (TestVerdict?)null;
        string text = verdict.HasValue ? OutputText.Verdict(verdict.Value) : _live ? "运行中" : "等待结果";
        Decision.Text = $"工位 {CurrentStation}    整体结论    {text}";
        Decision.Foreground = verdict switch
        {
            TestVerdict.Pass => Green, TestVerdict.Indeterminate => Amber, TestVerdict.Fail => Red, _ => Ink
        };
        Summary.BackgroundColor = Color.FromRgb(verdict switch
        {
            TestVerdict.Pass => 0xE0F3EBu, TestVerdict.Indeterminate => 0xFFF0D3u,
            TestVerdict.Fail => 0xFCE3DEu, _ => 0xE2F0FAu
        });
        _notice = null;
        var problems = new List<string>();
        foreach (var source in _frame.Snapshots.Where(s => s.Identity.Station == CurrentStation)
            .GroupBy(s => (s.Identity.Instance,s.Identity.Output)).Select(g => g.MaxBy(s => s.Identity.Revision)!))
        {
            if (source.Reason != "" && source.Identity.Instance != OutputCatalog.Run) problems.Add(source.Reason);
            foreach (var notice in source.Notices)
            {
                problems.Add(notice.Message);
                if (!Frozen && Canvas?.Page.Views.FirstOrDefault(v => v.View == "table" &&
                    v.Binding.Field == notice.Table && Canvas.Source(v.Id)?.Identity == source.Identity) is { } table)
                    _notice ??= (table.Id,notice);
            }
        }
        Locate.Visible = _notice.HasValue;
        Locate.Text = _locating ? "返回筛选" : "定位明细";
        var serial = _frame.Snapshots.FirstOrDefault(s => s.Identity.Station == CurrentStation &&
            s.Identity.Instance == OutputCatalog.Run && s.Identity.Output == "serial")?.Root.Value?.Text;
        string label = _frame.Historical ? "历史回放    " : Frozen ? "视图已冻结，结论仍更新    " : "";
        var messages = problems.Distinct().ToArray();
        string detail = _error.Length > 0 ? _error : messages.Length == 0 ? serial ?? "" : string.Join("   ",messages);
        Reason.ToolTipText = label + detail;
        Reason.Text = label + (_error.Length > 0 || messages.Length <= 1 ? detail :
            $"{messages.Length} 条提示    ·    {_notice?.Notice.Message ?? messages[0]}");
    }

    private void ToggleLocation()
    {
        if (_notice is not { } current || Canvas == null) return;
        _locating = !_locating;
        Canvas.Locate(current.Id,_locating ? current.Notice.Rows : null);
        Locate.Text = _locating ? "返回筛选" : "定位明细";
        if (_locating) Area.BringIntoView(Canvas.View(current.Id));
    }
}
