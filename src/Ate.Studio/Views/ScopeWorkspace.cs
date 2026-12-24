using Ate.Instruments.Zus;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;

namespace Ate.Views;

internal enum ScopeFile { Open, Save, Csv }

internal sealed partial class ScopeWorkspace : ContainerControl
{
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<ScopeFile, string?> _choose;
    private readonly ScopeDisplay _display = new();
    private CancellationTokenSource? _stop;
    private ZusWaveform? SelectedWave => _display.SelectedWave;
    private Action? _close;
    internal bool Busy => _stop != null;

    internal ScopeWorkspace(IUiDispatcher dispatcher, Func<ScopeFile, string?> choose)
    {
        InitializeLayout();
        _dispatcher = dispatcher;
        _choose = choose;
        ScopeChannel.Items = ["CH1", "CH2", "CH3", "CH4", "CH1 + CH2", "CH3 + CH4"];
        ScopeSource.Items = ["屏幕波形", "内存波形"];
        ScopeSource.SelectedIndex = ScopeChannel.SelectedIndex = 0;
        CheckScope.Click += (_, _) => Read(probe: true);
        AcquireScope.Click += (_, _) => Read(probe: false);
        OpenWfm.Click += (_, _) => FileOperation(ScopeFile.Open);
        ExportWfm.Click += (_, _) => FileOperation(ScopeFile.Save);
        ExportScopeCsv.Click += (_, _) => FileOperation(ScopeFile.Csv);
        ScopeBody.Child = _display;
        _display.SelectionChanged = Refresh;
        FitTrace.Click += (_, _) => _display.Fit();
        CancelScope.Click += (_, _) => _stop?.Cancel();
        Refresh();
    }

    internal void CloseWhenIdle(Action close)
    {
        _close = close;
        _stop?.Cancel();
    }

    private void Refresh()
    {
        HostField.IsEnabled = PortField.IsEnabled = CheckScope.IsEnabled = ScopeChannel.IsEnabled =
            ScopeSource.IsEnabled = AcquireScope.IsEnabled = OpenWfm.IsEnabled = !Busy;
        _display.CanSelect = FitTrace.IsEnabled = ExportWfm.IsEnabled = !Busy && SelectedWave != null;
        ExportScopeCsv.IsEnabled = !Busy && SelectedWave?.Unit == "V";
        CancelScope.IsEnabled = Busy;
    }

    private void Read(bool probe)
    {
        string host = HostField.Text, port = PortField.Text;
        int selection = ScopeChannel.SelectedIndex;
        int channel = selection switch { 4 => 1, 5 => 3, _ => selection + 1 };
        bool pair = selection is 4 or 5;
        var source = (ZusSource)ScopeSource.SelectedIndex;
        string channels = pair ? $"CH{channel} + CH{channel + 1}" : $"CH{channel}";
        Start(probe ? "正在查询设备与通道状态…" : $"正在读取 {channels}，运行中的仪器需等待触发…", async token =>
        {
            var endpoint = ScopeCommands.Endpoint(host, port);
            if (probe) return new(ScopeCommands.Status(await endpoint.ProbeAsync(token)));
            string Origin(string mode) => (source == ZusSource.Screen ? "屏幕" : "内存") + " · " +
                (mode == "未知" ? "运行状态未知" : mode);
            if (pair)
            {
                var group = await endpoint.CapturePairAsync(channel, channel + 1, source, token);
                string note = group.StoppedGridAligned ? "停止状态，时间网格一致。协议不提供触发编号。" :
                    "分路查询，不能确认同一次触发。";
                return Present($"{group.First.Model}    {Origin(group.First.RunMode)}", note, token,
                    ($"CH{channel}", group.First.Waveform), ($"CH{channel + 1}", group.Second.Waveform));
            }
            var shot = await endpoint.CaptureAsync(channel, source, token);
            string label = $"{shot.Model}    {channels} · {shot.Channel.Coupling}    {Origin(shot.RunMode)}";
            return Present(label, "", token, (channels, shot.Waveform));
        });
    }

    private void FileOperation(ScopeFile operation)
    {
        if (Busy || _choose(operation) is not { } path) return;
        var wave = SelectedWave;
        Start(operation == ScopeFile.Open ? "正在读取 WFM…" : "正在写入文件…", async token =>
        {
            if (operation == ScopeFile.Open)
                return Present("本地记录    " + Path.GetFileName(path), "", token,
                    ("记录", await ZusWaveform.OpenAsync(path, token)));
            if (operation == ScopeFile.Save) await wave!.SaveAsync(path, token);
            else await wave!.ExportCsvAsync(path, token);
            return new("已保存    " + Path.GetFileName(path));
        });
    }

    private sealed record Result(string Message, ScopeDisplay.Recording? Plot = null);
    private static Result Present(string label, string note, CancellationToken token,
        params (string Name, ZusWaveform Wave)[] traces) =>
        new(note.Length == 0 ? "横轴相对触发时刻。" : $"{note}    横轴相对各自触发时刻。",
            ScopeDisplay.Prepare(label, token, traces));

    private void Start(string progress, Func<CancellationToken, Task<Result>> work)
    {
        if (Busy) return;
        var stop = _stop = new();
        Status(progress);
        Refresh();
        _ = Task.Run(async () =>
        {
            Result? result = null;
            string? failure = null;
            try { result = await work(stop.Token); }
            catch (Exception e) { failure = stop.IsCancellationRequested ? "已取消。" : ScopeCommands.Error(e); }
            if (!_dispatcher.TryPost(() =>
            {
                _stop = null;
                stop.Dispose();
                if (_close != null) { _close(); return; }
                try
                {
                    if (result == null) Status(failure!, true);
                    else
                    {
                        if (result.Plot is { } plot) _display.ShowRecording(plot);
                        Status(result.Message);
                    }
                }
                finally { Refresh(); }
            })) stop.Dispose();
        });
    }

    private void Status(string message, bool failed = false)
    {
        ScopeStatus.Text = failed && SelectedWave != null ? message + "    仍显示上次成功读取的波形。" : message;
        ScopeStatus.Foreground = failed ? StudioUi.Danger : StudioUi.Body;
        ScopeStatus.ToolTipText = ScopeStatus.Text;
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));
}
