using System.Diagnostics;
using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Charts;
using SimpleSharp.SignalProcessing;
using Trace = Ate.Trace;

internal static class SignalChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Signals: " + message);
    }

    public static ScriptProject Project => new("""
        function acquire(command, _, station, route) {
            const left = route.Channel === "L";
            const peak = left ? 2 : 0.5;
            const angle = (left ? -20 : 40) * Math.PI / 180;
            const samples = Array.from({length:1024}, (_, i) => {
                const t = 2 * Math.PI * i / 8192;
                return 3 + peak * (Math.cos(512*t + angle) + 0.01*Math.cos(1024*t) + 0.001*Math.cos(360*t));
            });
            return ate.waveform(peak, samples, 1/8192, "Stereo", 100);
        }
        """, """
        ate.item("tone", ({waveform,raw}) => {
            if (waveform.clock !== "Stereo" || waveform.firstSample !== 100) throw new Error("clock");
            return raw;
        });
        """, """
        async function flow() {
            for (const role of ["left","right"]) {
                const result = await ate.device(role).read("capture", 0, {item:"tone",low:0,high:2});
                if (result.waveform.firstSample !== 100) throw new Error("alignment");
            }
        }
        """, (LabPlan.Blank with { SdkVersion = "1.0", Routes = [
            new("left", "acquire", "L", "left-{station}", "V"),
            new("right", "acquire", "R", "right-{station}", "V")] }).Text());

    // Independent, single-bin projection. No FFT or SimpleSharp code in the reference.
    private static (double Rms, double Phase) Reference(Trace t, double hz)
    {
        double c = 0, s = 0;
        for (int i = 0; i < t.Samples.Length; i++)
        {
            double theta = hz * t.Period * i * 2 * Math.PI;
            c += t.Samples[i] * Math.Cos(theta);
            s -= t.Samples[i] * Math.Sin(theta);
        }
        return (Math.Sqrt(2 * (c * c + s * s)) / t.Samples.Length, Math.Atan2(s, c) * 180 / Math.PI);
    }

    private static void Reject(Trace trace, int window = 1)
    {
        try { SignalReading.Analyze(trace, window); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid signal accepted");
    }

    public static void Run(string root, string output, string[] args)
    {
        var home = Path.Combine(root, "author");
        Publisher.Publish(home, "Stereo", 0, Project, default);
        string package = Path.Combine(root, "stereo.atepkg");
        Publisher.Export(home, "Stereo", 1, package);
        Directory.Delete(home, true);
        string history = Path.Combine(root, "history");
        var archive = FrozenChecks.Batch(package, history, "FFT", args.Contains("--published"), 0);
        var rows = archive.SearchAsync("FFT").Result.Rows;
        Check(rows.Length == 4, "station count");
        double maxHz = 0, maxRms = 0, maxPhase = 0, maxAverage = 0;
        foreach (var row in rows)
        {
            var opened = archive.ReadAsync(row.Key).Result;
            Check(opened.IntegrityVerified && opened.ReportVerified && opened.Traces.Length == 2, opened.Evidence);
            var l = opened.Traces[0];
            var r = opened.Traces[1];
            Check(l.Channel == "L" && r.Channel == "R" && l.FirstSample == 100 && l.Clock == "Stereo" &&
                SignalReading.Aligned(l, r) && l.Run == row.Key.Run, "metadata");
            var playback = MeasurementBook.Read(opened);
            Check(playback.Length == 4, "keep both script channels and their two waveforms");
            foreach (var trace in opened.Traces)
            {
                var step = opened.Run.Steps.Single(s => s.Outputs.GetValueOrDefault("channel")?.Text == trace.Channel);
                var wave = playback.Single(s => s.PeriodMs != null && s.Node == trace.Channel);
                var value = playback.Single(s => s.PeriodMs == null && s.Invocation(0) == step.Invocation.InvocationId);
                Check(wave.Count == 1024 && wave.Position(0) == 100 * 1000d / 8192 &&
                    wave.Position(1023) == 1123 * 1000d / 8192 && wave[500] == trace.Samples[500] &&
                    wave.Invocation(500) == step.Invocation.InvocationId && value[0] == step.Outputs["value"].Number,
                    "replay preserves the script time base and exact acquisition step");
            }
            var left = SignalReading.Analyze(l);
            var right = SignalReading.Analyze(r);
            foreach (var (y, peak, angle) in new[] { (left, 2d, -20d), (right, 0.5, 40d) })
            {
                var projection = Reference(y.Source, 512);
                var hann = SignalReading.Analyze(y.Source, 1, SpectrumWindow.Hann);
                foreach (var view in new[] { y, hann })
                {
                    maxHz = Math.Max(maxHz, Math.Abs(view.Frequency!.Value - 512));
                    maxRms = Math.Max(maxRms, Math.Max(Math.Abs(view.Amplitude!.Value - projection.Rms),
                        Math.Abs(view.Amplitude.Value - peak / Math.Sqrt(2))));
                    maxPhase = Math.Max(maxPhase, Math.Max(Math.Abs(view.Phase!.Value - projection.Phase),
                        Math.Abs(view.Phase.Value - angle)));
                }
                Check(Math.Abs(y.Statistics.Mean!.Value - 3) < 1e-10 && Math.Abs(y.ThdPercent!.Value - 1) < 1e-8 &&
                    Math.Abs(y.SnrDb!.Value - 60) < 1e-7, "DC, THD, SNR");
                var filtered = SignalReading.Analyze(y.Source, 5);
                Check(filtered.Warmup == 4 && filtered.Values.Length == 1020 && filtered.Spectrum!.SampleCount == 512, "FIR warmup and FFT segment");
                for (int i = 0; i < filtered.Values.Length; i++)
                    maxAverage = Math.Max(maxAverage, Math.Abs(filtered.Values[i] - y.Source.Samples.AsSpan(i, 5).ToArray().Average()));
            }
            maxPhase = Math.Max(maxPhase, Math.Abs(left.PhaseDifference(right)!.Value - 60));
            foreach (var bad in new[] { r with { Run = Guid.NewGuid() }, r with { Clock = null }, r with { Clock = "other" },
                r with { FirstSample = 101 }, r with { Period = 1e-3 }, r with { Samples = r.Samples[1..] } })
                Check(!SignalReading.Aligned(l, bad) && left.PhaseDifference(SignalReading.Analyze(bad)) == null, "alignment");
        }
        Check(maxHz < 1e-8 && maxRms < 1e-9 && maxPhase < 1e-7 && maxAverage < 1e-10, "reference tolerance");
        Console.WriteLine($"Max error: {maxHz:G5} Hz, {maxRms:G5} Vrms, {maxPhase:G5} deg, {maxAverage:G5} V moving average.");
        var pair = archive.ReadAsync(rows[0].Key).Result.Traces;
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) SignalReading.Analyze(pair[0]).PhaseDifference(SignalReading.Analyze(pair[1]));
        Check(timer.Elapsed.TotalSeconds < 3, "analysis time");
        Console.WriteLine($"100 stereo measurements in {timer.ElapsedMilliseconds} ms");
        var simple = new Trace(Guid.NewGuid(), [1,2,3,4], 0.01);
        Check(SignalReading.Analyze(simple).Spectrum == null && SignalReading.Analyze(simple with { Samples = new double[32] }).Phase == null,
            "short or zero signal");
        Reject(simple with { Samples = [1, double.NaN] });
        Reject(simple with { Period = 0 });
        Reject(simple, 4);
        using var ui = new StudioFixture(Path.Combine(root, "ui"), output, args, width:1920, height:1080);
        var model = ui.Model;
        model.RunnerStorage = history;
        ui.Session.PressKey(Key.R, KeyModifiers.Ctrl | KeyModifiers.Alt);
        ui.Wait(() => model.ReviewBusy);
        var panel = ui.Page("ReviewView");
        void Click(string key) { ui.Click(key, panel); ui.Wait(() => model.ReviewBusy); }
        Click("SourceKey");
        Check(model.ReviewRows.Length == 4, model.ReviewSummary);
        ui.Fill("FilterInput", "FFTB", panel);
        Click("QueryKey");
        Click("ReadKey");
        Check(model.ReviewRows.Length == 1 && model.ReviewIdentity.Contains("FFTB"), model.ReviewSummary);
        ui.Capture("studio-records");
        Click("SignalsKey");
        Check(model.SignalChart.Series.Count == 2 && model.SignalChart.XUnit == "ms" &&
            model.SpectrumInfo.Contains("60°") && model.SignalMetrics.Contains("512 Hz"), model.SpectrumInfo + model.SignalMetrics);
        var plot = panel.Find<WaveformView>("Plot");
        Check(plot.GetChannelRange("A") == plot.GetChannelRange("B"), "equal unit scale");
        var full = plot.EffectiveViewport.X;
        var bounds = plot.WindowBounds;
        ui.Session.Scroll(bounds.X + bounds.Width * 0.5, bounds.Y + bounds.Height * 0.5, 0, 3);
        ui.Session.WaitForIdle();
        Check(plot.EffectiveViewport.X != full, "wheel zoom");
        Click("FitKey");
        Check(plot.EffectiveViewport.X == full && plot.GetChannelRange("A") == plot.GetChannelRange("B"), "fit");
        ui.Capture("signals-scope");
        Click("ModeKey");
        Check(model.SignalChart.XUnit == "Hz", "spectrum");
        ui.Capture("signals-fft");
        ui.Fill("AverageInput", "5", panel);
        Click("WindowKey");
        Check(model.SpectrumInfo.Contains("1020") && model.SignalWindow.Contains("Hann"), model.SpectrumInfo);
        Click("ReferenceKey");
        Check(model.SignalChart.Series.Count == 1, "disable reference");
        Click("PrimaryKey");
        Check(model.SignalPrimary.Contains("right"), model.SignalPrimary);
        ui.Fill("AverageInput", "0", panel);
        Click("AnalyzeKey");
        Check(model.SignalChart.Series.Count == 0 && model.SpectrumInfo.Contains("窗口"), "bad filter reset");
        Console.WriteLine("Verified two original attachments per run, independent frequency, RMS, phase, THD, SNR, filters and Studio review.");
    }
}
