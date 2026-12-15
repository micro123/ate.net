using System.Diagnostics;
using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Charts;
using SimpleSharp.TestEngine;

internal static class QualityChecks
{
    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException("Quality: " + detail);
    }

    private static readonly PlanIdentity Plan = new("Reference", 1, "same");
    private static readonly QualityItem Item = new("电压", 1);
    private static QualityRun Example(int index, double? value, double low = 1, double high = 4, string unit = "V",
        Guid? group = null, string? serial = null)
    {
        var values = new Dictionary<QualityItem, MeasurementResult>();
        var verdict = value is { } v && (v > high || v < low) ? TestVerdict.Fail : TestVerdict.Pass;
        var summary = new RunSummary(new(Guid.NewGuid(), Guid.NewGuid()), serial ?? ("V" + index), "A",
            DateTimeOffset.UnixEpoch.AddSeconds(index), TestRunPurpose.Simulation, TestRunState.Completed, verdict, true, true, group, Plan);
        if (value.HasValue) values[Item] = new(Item.Name, unit, value.Value, low, high, verdict);
        return new(summary, true, values);
    }

    private static QualityResult Compute(params QualityRun[] runs) => new QualityAnalysis(Plan, runs).Analyze(Item, AttemptScope.All);

    private static void Numerical()
    {
        var samples = Enumerable.Range(1, 5).Select(i => Example(i, i)).ToArray();
        var result = Compute(samples.Reverse().ToArray());
        double spread = Math.Sqrt(2.5);
        Check(Math.Abs(result.Stats.Mean!.Value - 3) < 1e-12 &&
            Math.Abs(result.Stats.SampleStandardDeviation!.Value - spread) < 1e-12 &&
            Math.Abs(result.Cpk!.Value - 1 / (3 * spread)) < 1e-12, "hand calculation");
        Check(result.Distribution.Select(b => b.Count).SequenceEqual([2,1,2]) && result.Passed == 4 && result.Failed == 1 &&
            result.Pareto is [{ Count:1, CumulativePercent:100 }] && result.Samples[0].Value!.Value == 1, "bins and trend");
        Console.WriteLine($"Known sample: mean {result.Stats.Mean:G17}, sample sigma {result.Stats.SampleStandardDeviation:G17}, Cpk {result.Cpk:G17}");
        var flat = Compute(Example(0, 3), Example(1, 3));
        Check(flat.Cpk == null && flat.Availability == "零方差" && flat.Distribution is [{ Count:2 }], "constant");
        Check(Compute(Example(0, 3)).Cpk == null && Compute().Stats.ValidCount == 0, "empty and singleton");
        Check(Compute(Example(1, 1), Example(2, 2, 2)).Availability == "限值变化", "changing limits");
        Check(Compute(Example(1, 1), Example(2, 2, unit:"mV")).Availability == "单位冲突", "unit conflict");
        Check(Compute(Example(1, 1, 2, 2), Example(2, 2, 2, 2)).Availability == "规格宽度为零", "point limit");
        Check(Compute(Example(1, 7), Example(2, 8)).Cpk < 0, "negative capability is not clamped");
        var row = Example(1, 3);
        var invalid = Compute(Example(0, null), Example(1, double.NaN), Example(2, double.PositiveInfinity),
            row with { Verified = false }, row with { Summary = row.Summary with { State = TestRunState.Error } },
            row with { Summary = row.Summary with { State = TestRunState.Cancelled } });
        Check(invalid is { Missing:1, Invalid:2, Unverified:1, Abnormal:2, Stats.ValidCount:0, Cpk:null },
            "missing and invalid");
        var group = Guid.NewGuid();
        var records = new QualityAnalysis(Plan, [Example(1, 0, group:group, serial:"ab"), Example(2, 2, group:group, serial:"AB"),
            Example(3, 2, serial:"AB"), Example(4, 2, serial:"AB"),
            row with { Summary = row.Summary with { Purpose = TestRunPurpose.LiveDebug } },
            row with { Summary = row.Summary with { Plan = Plan with { Version = 2 } } },
            row with { Summary = row.Summary with { Plan = Plan with { Digest = "other" } } }]);
        Check(records is { First:3, FirstPassed:2, Retests:1, Excluded:3 } &&
            records.Analyze(Item, AttemptScope.Retest) is { Passed:1, Stats.ValidCount:1 }, "explicit retest");
        var many = Enumerable.Range(0, 10000).Select(n => Example(n, n % 7)).ToArray();
        var watch = Stopwatch.StartNew();
        var dataset = new QualityAnalysis(Plan, many);
        result = dataset.Analyze(Item, AttemptScope.First);
        Check(watch.Elapsed.TotalSeconds < 2 && result.Stats.ValidCount == 10000 && result.Distribution.Sum(b => b.Count) == 10000, "10K budget");
        Console.WriteLine($"10,000 measurements in {watch.ElapsedMilliseconds} ms");
    }

    private static ScriptProject Source => new("""
        function exchange(command, argument, station) {
            if (argument < 0) throw new Error("simulated error");
            return "ABCD".indexOf(station) + 1;
        }
        """, "function evaluate(item, raw){return raw;}", """
        function* flow(station, serial) {
            if (serial !== "missing") yield test("电压", "read", serial === "error" ? -1 : 0, "identity", "V", 1, 3);
            yield test("电流", "read", 0, "identity", "A", 1, 2);
        }
        """);

    private static async Task CreateHistory(string history, bool published)
    {
        var release = Publisher.Publish(history, "Quality", 0, Source, default);
        string package = Path.Combine(history, "quality.atepkg");
        Publisher.Export(history, "Quality", 1, package);
        var archive = FrozenChecks.Batch(package, history, "Q", published, 1);
        await using (var line = new ScriptLine(history, release, true))
        {
            foreach (var (serial, retest) in new[] { ("repeat",false), ("repeat",true), ("missing",false), ("error",false) })
            {
                await line.Start("A", serial, retest);
                line.Retire("A");
            }
        }
        await ScriptBench.RunAsync(history, Source, "B", "debug", projectName:"Quality");
        var index = await archive.SearchAsync("");
        var snapshot = await QualityAnalysis.ReadAsync(archive, index, new("Quality", 1, release.Digest), default);
        var result = snapshot.Analyze(snapshot.Items.Single(x => x.Name == "电压"), AttemptScope.First);
        Check(snapshot is { First:7, FirstPassed:4, Retests:1, Excluded:1 } &&
            result is { Missing:1, Abnormal:1, Passed:4, Failed:1, Stats.ValidCount:5 } &&
            result.Pareto.Select(p => p.Count).SequenceEqual([2,1,1]), $"archive {snapshot.First} {snapshot.FirstPassed} {result}");
        Check(result.Pareto[0].Name == "电流" && result.Pareto[0].CumulativePercent == 50 &&
            result.Pareto[^1].CumulativePercent == 100, "Pareto");
    }

    public static void Run(string root, string output, string[] args)
    {
        Numerical();
        var history = Path.Combine(root, "runner");
        CreateHistory(history, args.Contains("--published")).GetAwaiter().GetResult();
        using var ui = new StudioFixture(Path.Combine(root, "ui"), output, args, width:1920, height:1080);
        var model = ui.Model;
        model.RunnerStorage = history;
        ui.Session.PressKey(Key.R, KeyModifiers.Ctrl | KeyModifiers.Alt);
        ui.Wait(() => model.ReviewBusy);
        var page = ui.Page("ReviewView");
        ui.Click("SourceKey", page);
        ui.Wait(() => model.ReviewBusy);
        ui.Click("ReadKey", page);
        ui.Wait(() => model.ReviewBusy);
        var tabs = page.Find<TabControl>("Tabs");
        ui.Session.ClickAt(tabs.WindowBounds.X + 202, tabs.WindowBounds.Y + 16);
        ui.Session.WaitForIdle();
        Check(tabs.SelectedIndex == 2 && model.ReviewTab == 2, "switch to quality tab");
        var quality = page.Find<ComponentHost>("QualityView").MountedComponent!;
        void Click(string name) { ui.Click(name, quality); ui.Wait(() => model.ReviewBusy); }
        Click("AnalyzeKey");
        Check(model.QualityResult is { Stats.ValidCount:5 } && model.QualityPlot.Series.Count == 3 && model.QualityRows.Length == 7,
            model.QualityCaption + model.QualityStats + model.ReviewSummary);
        ui.Capture("quality-trend");
        Check(quality.Find<CartesianChart>("Plot").LastProjectedPoints > 0, "chart must have rendered");
        Click("HistogramKey");
        var plot = quality.Find<CartesianChart>("Plot");
        Check(model.QualityRows.Length == 3 && plot.LastProjectedPoints > 0 &&
            plot.EffectiveViewport.X.Minimum < 1 && plot.EffectiveViewport.X.Maximum > 3, "distribution width");
        ui.Capture("quality-bins");
        Click("ParetoKey");
        Check(model.QualityRows[0].Note == $"{50d:F1}%" && plot.LastProjectedPoints > 0, "cumulative share");
        ui.Capture("quality-pareto");
        Click("ScopeKey");
        Check(model.QualityScope == "仅复测" && model.QualityResult!.Stats.ValidCount == 1 && model.QualityRows.Length == 0,
            "single retest");
        Click("ScopeKey");
        Click("ItemKey");
        Click("TrendKey");
        Check(model.QualityItemName.Contains("电流") && model.QualityResult!.Stats.ValidCount == 7, "all attempts");
        var area = quality.Find<DataGrid<int>>("Details").WindowBounds;
        ui.Session.ClickAt(area.X + 20, area.Y + 50);
        ui.Session.WaitForIdle();
        var serial = model.QualityResult!.Samples[0].Run.Serial;
        Click("InspectKey");
        Check(tabs.SelectedIndex == 0 && model.ReviewIdentity.Contains(serial), "trace point to original record " + model.ReviewIdentity);
        Console.WriteLine("Simulation-only selection, verified first/retest groups, gaps, Pareto and drill-through passed.");
    }
}
