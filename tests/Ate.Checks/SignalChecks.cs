using System.Diagnostics;
using Ate;
using Ate.Scripts;
using Ate.DataFiles;
using Ate.Visual;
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

    private static void StatisticsAndUnits()
    {
        static double Measure(BlockKind kind, params double[] input) => Signals.Measure(kind, new(input, 1, "V"));
        static Statistics Offline(params double[] values) =>
            DataAnalysis.Calculate(new("key","sample","V",values), 1, values.Length);

        // Partial cycles at both ends must not bias the frequency or the high-time fraction.
        double[] pulses = [-2, 2, -2, -2, -2, 2, -2, -2, -2, 2, -2];
        Check(Measure(BlockKind.CrossingFrequency, pulses) == 250 && Measure(BlockKind.DutyCycle, pulses) == 25,
            "complete cycles at a one-millisecond interval");
        foreach (var input in new[] { pulses[..8], new double[12] })
            foreach (var kind in new[] { BlockKind.CrossingFrequency, BlockKind.DutyCycle })
            {
                try { Measure(kind, input); throw new Exception("Invalid timing accepted"); }
                catch (InvalidDataException) { }
            }

        foreach (double level in new[] { 1e-200, 1e200, double.MaxValue, 0d })
            Check(Measure(BlockKind.Rms, level, level) == level && Offline(level,level).Rms == level, "scaled RMS");
        Check(Measure(BlockKind.StdDev,3,4) == .5 && Math.Abs(Offline(3,4).Deviation!.Value - Math.Sqrt(.5)) < 1e-15 &&
            Offline(3).Deviation == null && Measure(BlockKind.StdDev,3) == 0, "population versus sample");
        Check(Offline(1e16,1e16+2,1e16+4).Deviation == 2, "large offset");
        var range = new MeasurementSeries("k","t","V",[100,3,double.NaN,4,-100],limits:new(0,3),
            verdicts:[SimpleSharp.TestEngine.TestVerdict.Fail,SimpleSharp.TestEngine.TestVerdict.Pass,
                SimpleSharp.TestEngine.TestVerdict.NotEvaluated,SimpleSharp.TestEngine.TestVerdict.Fail,SimpleSharp.TestEngine.TestVerdict.Fail]);
        var part = DataAnalysis.Calculate(range,2,4);
        Check(part is { Valid:2, Missing:1, Low:3, High:4, Mean:3.5, Failures:1 } &&
            DataAnalysis.Calculate(range,3,3) is { Valid:0, Missing:1, Rms:null } &&
            DataAnalysis.Calculate(range,6,8) is { Valid:0, Missing:0 }, "inclusive endpoints and gaps");
        Check(DataAnalysis.Calculate(new("k","t","V",[3,4],limits:new(0,3),periodMs:1),1,2).Failures == 0,
            "waveform review band changes no verdict");
        foreach (var input in new double[][] { [], [0,double.NaN], [1,double.PositiveInfinity] })
        {
            try { Measure(BlockKind.Rms,input); throw new Exception("Partial waveform accepted"); }
            catch (InvalidDataException) { }
        }
        try { Signals.Measure(BlockKind.StdDev,new([2,4],1,"V"),new(true)); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        Check(ScalarMath.Units.Length == 29 && ScalarMath.Factor("kΩ","Ω") == 1000 &&
            ScalarMath.Factor("1","%") == 100 && ScalarMath.Factor("mA","A") == .001 &&
            ScalarMath.Factor("Ohm","Ω") == null && ScalarMath.Factor("us","ms") == null &&
            ScalarMath.Factor("V","A") == null && LabPlan.Unit("°C") && LabPlan.Unit("us") &&
            LabPlan.Unit("Ohm") && !LabPlan.Unit("Ω") && !LabPlan.Unit("degC") &&
            ScalarMath.Unit(BlockKind.Divide, "kW","W") == "kW/(W)" &&
            ScalarMath.Unit(BlockKind.Multiply, "A","kV") == "kW", "project spellings and scale");
    }

    private static void LegacyUnits(string root)
    {
        // Schema 1 wrote display text, including micro sign U+00B5 and Greek capital omega.
        // Pin every pair to the original quotient, including pairs with no allowed conversion.
        (string[] Names, double[] Scales)[] families =
        [
            (["mV","V","kV"], [.001,1,1000]), (["mA","A","kA"], [.001,1,1000]),
            (["mW","W","kW","MW"], [.001,1,1000,1e6]), (["var","kvar","Mvar"], [1,1000,1e6]),
            (["Wh","kWh","MWh"], [1,1000,1e6]), (["Hz","kHz","MHz"], [1,1000,1e6]),
            (["µs","ms","s","min","h"], [1e-6,.001,1,60,3600]), (["1","%"], [1,.01]),
            (["Ω","kΩ","MΩ"], [1,1000,1e6])
        ];
        var names = families.SelectMany(f => f.Names).ToArray();
        Check(ScalarMath.Units.SequenceEqual(names), "legacy unit menu order");
        foreach (var (units, scales) in families)
            for (int i = 0; i < units.Length; i++)
                foreach (string target in names)
                {
                    int at = Array.IndexOf(units, target);
                    double? expected = at < 0 ? null : scales[i] / scales[at];
                    Check(ScalarMath.Factor(units[i], target) == expected, $"legacy conversion {units[i]} to {target}");
                }
        var project = new VisualProject("LegacyUnits", names.Select((unit, i) =>
            new Block("u" + i, BlockKind.Constant, "信号 " + i, Value: 1, Unit: unit)).ToArray());
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "units.json");
        File.WriteAllBytes(path, project.Bytes());
        var copy = VisualProject.Read(path);
        Check(copy.Schema == 1 && copy.Digest() == project.Digest() && copy.Blocks.Select(b => b.Unit).SequenceEqual(names),
            "original unit strings and project digest survive schema 1 read/write");
        var band = new LimitRange(1, 2);
        foreach (double x in new[] { Math.BitDecrement(1), 1, Math.BitIncrement(1), Math.BitDecrement(2), 2, Math.BitIncrement(2) })
        {
            double rms = Signals.Measure(BlockKind.Rms, new([x, x], 1, "V"));
            Check(rms == x && band.Compare(rms) == (x < 1 ? ReadingState.Low : x > 2 ? ReadingState.High : ReadingState.Pass),
                "RMS either side of inclusive threshold");
        }
    }

    public static void Run(string root, string output, string[] args)
    {
        StatisticsAndUnits();
        LegacyUnits(root);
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
