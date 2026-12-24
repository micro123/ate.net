using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

public sealed partial class MonitorView
{
    private CancellationTokenSource? _playing;
    private void Step(int offset) => Seek(Cursor + offset);
    private void NextAlert() => Seek(Selected!.NextAlert(Cursor));
    private void Zoom(bool inward) => Plot.Zoom(inward);
    private void FitPlot() => Plot.Fit();

    private void UpdateWindow()
    {
        if (Selected is not { } s) return;
        Minimum.Text = Plot.Bottom == Plot.Top ? "" : EngineeringText.Format(Plot.Bottom, s.Unit, 5);
        Maximum.Text = EngineeringText.Format(Plot.Top, s.Unit, 5);
        Maximum.VerticalAlignment = Plot.Bottom == Plot.Top ? Alignment.Center : Alignment.Start;
        First.Text = Plot.First == Plot.Last ? "" : EngineeringText.Position(s, Plot.First);
        Last.Text = Plot.First == Plot.Last ? "" : EngineeringText.Position(s, Plot.Last);
        ZoomIn.IsEnabled = Plot.Last - Plot.First >= 2;
        ZoomOut.IsEnabled = Fit.IsEnabled = Plot.Last - Plot.First + 1 < s.Count;
    }

    private void UpdateCursor()
    {
        if (Selected is not { } s) return;
        Readout.Show(s, Cursor);
        string position = EngineeringText.Position(s, Cursor);
        Position.Text = $"{(Cursor == s.Count - 1 ? "末次" : "游标")}  {position}";
        Position.ToolTipText = s.Completed(Cursor) is { } t ? $"{t.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}" : position;
        string Value(double n) => EngineeringText.Format(n, s.Unit, 7);
        Stats.ToolTipText = Stats.Text = $"最小  {Value(s.Min)}    均值  {Value(s.Mean)}    最大  {Value(s.Max)}    共 {s.Count} 点";
        AlertsTotal.Foreground = s.Failures > 0 ? Red : s.Reviews > 0 ? Amber : Muted;
        AlertsTotal.Text = s.Reviews > 0 ? $"异常 {Total(s)} 点" :
            s.ReviewBand ? $"范围外 {s.Failures} 点" :
            s.HasAlert || s.Limits != null ? $"超限 {s.Failures} 点" : "";
        Back.IsEnabled = Cursor > 0;
        Next.IsEnabled = Cursor < s.Count - 1;
        Alert.IsEnabled = s.HasAlert;
        PlayButton.IsEnabled = s.Count > 1;
        CursorChanged?.Invoke();
    }

    public void Seek(int index)
    {
        if (Selected == null || (uint)index >= Selected.Count) return;
        _autoSelect = false;
        StopPlaying();
        if (Live && !Frozen) ToggleFreeze();
        SetCursor(index);
    }

    private void SetCursor(int index)
    {
        Cursor = index;
        Plot.Move(index);
        UpdateCursor();
    }

    private void StopPlaying()
    {
        if (_playing == null) return;
        _playing.Cancel();
        _playing = null;
        PlayButton.Text = "播放";
    }

    private void Play()
    {
        if (_playing != null) { StopPlaying(); return; }
        if (Selected is not { Count: > 1 } series || Dispatcher is not { } ui) return;
        if (Live && !Frozen) ToggleFreeze();
        if (Cursor == series.Count - 1) SetCursor(0);
        _playing = new();
        PlayButton.Text = "暂停";
        _ = Advance(_playing);

        async Task Advance(CancellationTokenSource playback)
        {
            using (playback)
            {
                try
                {
                    // Keep one update in flight. This never schedules instrument commands.
                    int stride = (series.Count + 299) / 300;
                    int delay = series.Count <= 16 ? 500 : 80;
                    while (!playback.IsCancellationRequested)
                    {
                        await Task.Delay(delay, playback.Token).ConfigureAwait(false);
                        if (!await ui.InvokeAsync(() =>
                        {
                            if (_playing != playback) return false;
                            if (!IsEffectivelyVisible) { StopPlaying(); return false; }
                            SetCursor(Math.Min(series.Count - 1, Cursor + stride));
                            if (Cursor < series.Count - 1) return true;
                            StopPlaying();
                            return false;
                        }).ConfigureAwait(false)) return;
                    }
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
            }
        }
    }
}
