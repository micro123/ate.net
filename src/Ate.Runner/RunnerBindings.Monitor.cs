using Ate.Controls;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Runner;

public sealed partial class RunnerBindings
{
    private readonly Dictionary<string, MeasurementBook> _books = [];
    private CancellationTokenSource? _channelRequest;
    private PcsCase[] _conditions = [];
    private bool _initializing;
    private MonitorView Monitor => _view.Find<MonitorView>("Monitor");
    private ComboBox Stations => _view.Find<ComboBox>("MonitorStation");
    private ComboBox Source => _view.Find<ComboBox>("MonitorSource");
    private string[] _monitorIds = [];
    private string Station => _monitorIds[Math.Max(0, Stations.SelectedIndex)];
    private string[] VisibleStations => _model.Independent ? [_model.Selected!] : _model.ScanOrder;

    private void ClearObservation(RunnerJob job)
    {
        if (!_model.Independent && !job.Running && !job.Finished) StationScroll.VerticalOffset = 0;
        foreach (var s in job.Stations)
        {
            _books.Remove(s.Id);
            _pageObservers.Remove(s.Id);
        }
    }

    private void StartObservation(RunnerJob job)
    {
        ClearObservation(job);
        foreach (var s in job.Stations)
        {
            _books.Add(s.Id, new());
            if (_model.HasPages && _model.Package?.Visual is { } project)
                _pageObservers.Add(s.Id, new(project, s.Serial));
        }
    }

    private void SetupMonitor()
    {
        _model.Reading += OnReading;
        Stations.SelectionChanged += (_, _) => { if (!_initializing && _model.Monitoring) ShowMonitor(true); };
        Source.SelectionChanged += (_, _) => { if (!_initializing && _model.Monitoring) ShowMonitor(true); };
    }

    private void UpdateMonitor(string? name)
    {
        if (name == nameof(RunnerModel.Monitoring) && _model.Monitoring)
        {
            _initializing = true;
            _monitorIds = VisibleStations;
            Stations.Items = _monitorIds.Select(id => $"工位 {id}").ToArray();
            var row = ReviewGrid.SelectedIndex;
            string? focus = (uint)row < _visible.Length ? _visible[row].Station : _scope;
            Stations.SelectedIndex = Math.Max(0, Array.IndexOf(_monitorIds, focus));
            Stations.IsEnabled = _monitorIds.Length > 1;
            _conditions = _model.Package?.Visual?.InspectionPlan()?.Cases.Where(c => c.Capture != null).ToArray() ?? [];
            Source.Visible = _conditions.Length > 0;
            Source.Items = new[] { "执行读数" }.Concat(_conditions.Select(c => $"{c.Id}    {c.Capture!.Source}")).ToArray();
            Source.SelectedIndex = 0;
            _initializing = false;
        }
        if (name == nameof(RunnerModel.Monitoring))
        {
            if (_model.Monitoring) ShowMonitor(true);
            else
            {
                _channelRequest?.Cancel();
                _channelRequest = null;
                Monitor.Show([], reset: true);
            }
        }
        if (name == nameof(RunnerModel.Finished) && _model.Finished && _model.Monitoring && Source.SelectedIndex <= 0)
            ShowMonitor(false);
    }

    private void OnReading(NodeEvent e)
    {
        if (!_books.TryGetValue(e.Station, out var book)) return;
        book.Observe(e);
        if (_model.Monitoring && Station == e.Station && Source.SelectedIndex <= 0) Monitor.RequestRefresh(book.Snapshot);
    }

    private void ShowMonitor(bool reset)
    {
        _channelRequest?.Cancel();
        _channelRequest = null;
        var view = Monitor;
        string id = Station;
        string serial = _model[id].Serial;
        var title = _view.Find<TextBlock>("MonitorTitle");
        title.Text = $"数值监视    工位 {id}    {serial}";
        if (Source.SelectedIndex > 0)
        {
            var condition = _conditions[Source.SelectedIndex - 1];
            title.Text += $"    {condition.Capture!.Clock}";
            view.EmptyMessage = "正在读取工况记录…";
            view.Show([], reset: true);
            var request = _channelRequest = new();
            var token = request.Token;
            var dispatcher = Application.Current!.Dispatcher;
            _ = Task.Run(() =>
            {
                MeasurementSeries[] channels = [];
                string? error = null;
                try { channels = MeasurementBook.Channels(condition, token); }
                catch (Exception ex) { error = ex.Message; }
                dispatcher.TryPost(() =>
                {
                    request.Dispose();
                    if (_channelRequest != request || token.IsCancellationRequested) return;
                    _channelRequest = null;
                    view.EmptyMessage = error ?? "没有采样";
                    view.Show(channels);
                });
            });
            return;
        }
        view.EmptyMessage = _model.Finished ? "该工位没有可用读数" :
            _model.Package?.Visual == null ? "脚本工程在运行完成后显示读数" : "正在等待第一条读数…";
        var series = _model.Readings.GetValueOrDefault(id) ?? _books.GetValueOrDefault(id)?.Snapshot() ?? [];
        view.Show(series, live: !_model.Finished, reset: reset);
    }
}
