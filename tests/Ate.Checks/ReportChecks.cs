using System.Diagnostics;
using System.Text.Json;
using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static class ReportChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception("Reports: " + message);
    }

    private static readonly ScriptProject Source = new("function exchange(command, argument) { return argument; }",
        "function evaluate(item, value) {return value;}", """
        function* flow(station, serial) {
            yield test("V <负载> & 测量", "read", 4.123, "identity", "V", 4, 5);
            for (let i=2; i<7; ++i) yield test("频率 " + i, "read", i, "identity", "Hz", 2, 5);
            yield test("纹波", "read", 1.0001, "identity", "mV", 0, 1);
        }
        """);

    private static void Invalid(Action action)
    {
        try { action(); throw new Exception("Invalid data accepted"); }
        catch (InvalidDataException) { }
        catch (JsonException) { }
    }

    private static async Task<RunKey> Validate(string storage, bool published)
    {
        Publisher.Publish(storage, "Reports", 0, Source, default);
        var path = Path.Combine(storage, "first.atepkg");
        Publisher.Export(storage, "Reports", 1, path);
        var archive = FrozenChecks.Batch(path, storage, "R", published, 1);
        var key = (await archive.SearchAsync("RA")).Rows.Single().Key;
        var record = await archive.ReadAsync(key);
        var template = ReportTemplate.Default with { PageSize = 3, Decimals = 2 };
        var doc = HistoryReport.Build(template, key, record);
        Check(doc.Pages.Select(p => p.Length).SequenceEqual([3,3,1]) &&
            doc.Pages.SelectMany(p => p).Select(row => row.Id).SequenceEqual(Enumerable.Range(1,7)), "pagination");
        Check(doc.Pages[0][0] is { Value:"4.12", Unit:"V", Limits:"[4, 5]", Verdict:"合格" } &&
            doc.Pages[1][2] is { Unit:"Hz", Verdict:"超限" } &&
            doc.Pages[2][0] is { Value:"1.00", Raw:"1.0001", Unit:"mV", Verdict:"超限" }, "frozen verdict");
        string html = doc.Html();
        string noChart = HistoryReport.Build(template with { Footer = "<signed>", HideSummary = true }, key, record).Html();
        Check(!noChart.Contains("<meter") && noChart.Split("&lt;signed&gt;").Length == 4, "hide chart and escape footer");
        Check(html.Split("<section>").Length == 4 && html.Contains("第 3 / 3 页") && html.Contains(HistoryReport.Missing)
            && html.Contains("V &lt;负载&gt; &amp; 测量") && html.Split("仅仿真").Length == 4 &&
            html.Split(key.Run.ToString("N")).Length == 4 && html.Contains("break-before:page"), "encoded report");
        Invalid(() => HistoryReport.Build(template, key, record with { ReportVerified = false }));
        Invalid(() => HistoryReport.Build(template, key, record with { IntegrityVerified = false }));
        Invalid(() => HistoryReport.Build(template, key with { Run = Guid.NewGuid() }, record));
        var empty = HistoryReport.Build(template, key, record with
        {
            Run = record.Run with { State = SimpleSharp.TestEngine.TestRunState.Cancelled, Steps = [] }
        });
        Check(empty.Pages is [{ Length: 0 }] && empty.Html().Contains("无测量结果") && empty.Result.Contains("待复核"), "empty page");
        Invalid(() => (template with { PageSize = 0 }).Validate());
        Invalid(() => (template with { Decimals = 10 }).Validate());
        Invalid(() => (template with { Format = 2 }).Validate());
        Invalid(() => (template with { Fields = [.. template.Fields.Skip(1), template.Fields.Last()] }).Validate());
        string bad = Path.Combine(storage, "invalid.atereport");
        File.WriteAllText(bad, "{\"Format\":1,\"Format\":2}");
        Invalid(() => ReportTemplate.Open(bad));
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++) Check(HistoryReport.Build(template, key, record).Html() == html, "determinism");
        Check(watch.Elapsed.TotalSeconds < 3, "1000 report budget");
        Console.WriteLine($"1000 reports (7 items, 3 pages) in {watch.ElapsedMilliseconds} ms");
        return key;
    }

    private static async Task Legacy(string root)
    {
        var inputs = "ABCD".Select(s => new StationInput(s.ToString(), "OLD" + s)).ToArray();
        var program = new ProductProgram("PLUS", 2, 3, true, Limits: Metric.All.Select(m => m.Default).ToArray());
        var batch = await SimulationBatch.RunAsync(root, inputs, new(program, program.Validate(), DateTimeOffset.UtcNow),
            true, default, _ => { });
        var archive = new RunArchive(root);
        foreach (var result in batch.Results)
        {
            var key = new RunKey(batch.Id, result.StationRunId);
            var record = await archive.ReadAsync(key);
            Console.WriteLine($"RMS {result.StationId} {record.Run.State} sim={record.Run.Simulation} report={record.ReportVerified} integrity={record.IntegrityVerified} {record.Evidence}");
            if (result.StationId == "C")
            {
                Check(!record.IntegrityVerified, "incomplete disconnect evidence");
                Invalid(() => HistoryReport.Build(ReportTemplate.Default, key, record));
                continue;
            }
            var report = HistoryReport.Build(ReportTemplate.Default, key, record);
            Check(report.Pages[0].Length == 7 && report.Pages[0][0] is { Name:"RMS", Limits:"≤ 3", Unit:"V" } &&
                report.Pages[0][^1].Unit == "mW", "legacy metrics");
        }
    }

    public static void Run(string root, string output, string[] args)
    {
        string storage = Path.Combine(root, "runner");
        var key = Validate(storage, args.Contains("--published")).GetAwaiter().GetResult();
        Legacy(Path.Combine(root, "legacy")).GetAwaiter().GetResult();
        string template = Path.Combine(root, "simulation.atereport");
        string first = Path.Combine(root, "first.html");
        string second = Path.Combine(root, "second.html");
        for (int visit = 0; visit < 2; visit++)
        {
            using var ui = new StudioFixture(Path.Combine(root, "ui"), output, args, width:1920, height:1080);
            var model = ui.Model;
            string? target = visit == 0 ? first : second;
            model.ChooseReportPath = name => target;
            model.ChooseTemplatePath = save => template;
            model.RunnerStorage = storage;
            ui.Session.PressKey(Key.R, KeyModifiers.Ctrl | KeyModifiers.Alt);
            void Wait() => ui.Wait(() => model.ReviewBusy);
            Wait();
            var page = ui.Page("ReviewView");
            ui.Fill("FilterInput", "RA", page);
            ui.Click("SourceKey", page);
            Wait();
            ui.Click("ReadKey", page);
            Wait();
            var tabs = page.Find<TabControl>("Tabs");
            ui.Session.ClickAt(tabs.WindowBounds.X + 282, tabs.WindowBounds.Y + 16);
            ui.Session.WaitForIdle();
            Check(tabs.SelectedIndex == 3 && model.ReviewTab == 3, "switch to designer");
            var report = page.Find<ComponentHost>("ReportView").MountedComponent!;
            void Click(string id) { ui.Click(id, report); Wait(); }
            void Select(string id, int position)
            {
                var bounds = report.Find<DataGrid<int>>(id).WindowBounds;
                ui.Session.ClickAt(bounds.X + 28, bounds.Y + 47 + position * 30);
                ui.Session.WaitForIdle();
            }
            if (visit == 0)
            {
                ui.Fill("TitleInput", "通道检查 <样品> & 版本", report);
                ui.Fill("SizeInput", "0", report);
                Check(model.ReportPreview == null && model.ReportLines.Length == 0, "invalid page size clears preview");
                ui.Fill("SizeInput", "3", report);
                ui.Fill("DigitsInput", "2", report);
                Select("Fields", 2);
                Click("ToggleKey");
                Click("UpKey");
                Click("SaveKey");
                Check(File.Exists(template), model.ReportMessage);
                ui.Fill("TitleInput", "未保存", report);
                Click("SaveKey");
                Check(ReportTemplate.Open(template).Title != model.ReportTitle, "template overwrite");
            }
            Click("OpenKey");
            Check(model.ReportTitle == "通道检查 <样品> & 版本" && model.ReportLines.Length == 3 &&
                model.ReportPreview?.Headers.Select(h => h.Name).SequenceEqual(["工位","结束 UTC","开始 UTC","复测组"]) == true &&
                model.ReportDetails.Contains(HistoryReport.Missing), model.ReportMessage + " " + model.ReportDetails);
            ui.Capture("report-preview");
            Click("NextKey");
            Click("NextKey");
            Check(model.ReportLines is [{ Id:7, Verdict:"超限" }] && model.ReportNumber == "第 3 / 3 页", "last page");
            Select("Results", 0);
            Check(model.ReportMessage.Contains("1.0001"), "raw measurement");
            Click("PrevKey");
            Check(model.ReportLines is [{Id:4}, {Id:5}, {Id:6}], "back");
            Click("ExportKey");
            Check(File.Exists(target) && File.ReadAllText(target).Contains("&lt;样品&gt; &amp;"), model.ReportMessage);
            Click("ExportKey");
            Check(model.ReportMessage.Contains("无法导出"), "report overwrite");
            if (visit == 0)
            {
                Publisher.Publish(storage, "Reports", 1, Source with { Flow = Source.Flow.Replace("4.123", "4.56") }, default);
                target = null;
                Click("ExportKey");
                Check(!File.Exists(second), "cancelled export");
            }
            else
            {
                Check(File.ReadAllBytes(first).SequenceEqual(File.ReadAllBytes(second)), "regenerate without current source");
                var source = Path.Combine(storage, key.Batch.ToString("N"), "source", "flow.js");
                File.AppendAllText(source, "\n// tamper");
                target = Path.Combine(root, "invalid.html");
                Click("ExportKey");
                Check(!File.Exists(target) && model.ReportMessage.Contains("无法导出"), "tamper after preview");
                ui.Session.ClickAt(tabs.WindowBounds.X + 36, tabs.WindowBounds.Y + 16);
                ui.Session.WaitForIdle();
                ui.Click("QueryKey", page);
                Wait();
                Check(model.ReportPreview == null && model.ReportLines.Length == 0 && model.ReportReference == "", "clear stale results");
            }
        }
        using (var narrow = new StudioFixture(Path.Combine(root, "small"), output, args, width:960, height:600))
        {
            narrow.Session.PressKey(Key.R, KeyModifiers.Ctrl | KeyModifiers.Alt);
            narrow.Wait(() => narrow.Model.ReviewBusy);
            var view = narrow.Shell.Find<ScrollViewer>("ReviewViewport");
            var page = narrow.Page("ReviewView");
            var tabs = page.Find<TabControl>("Tabs");
            narrow.Session.ClickAt(tabs.WindowBounds.X + 282, tabs.WindowBounds.Y + 16);
            narrow.Session.WaitForIdle();
            var report = page.Find<ComponentHost>("ReportView").MountedComponent!;
            var file = Path.Combine(root, "narrow.atereport");
            narrow.Model.ChooseTemplatePath = _ => file;
            narrow.Fill("TitleInput", "窄窗", report);
            Check(view.ScrollableWidth > 0 && view.ScrollableHeight > 0, $"narrow viewport {view.WindowBounds}");
            view.BringIntoView(report.Find<Button>("SaveKey"));
            narrow.Session.WaitForIdle();
            narrow.Click("SaveKey", report);
            Check(ReportTemplate.Open(file).Title == "窄窗", "narrow field edit and save");
        }
        Console.WriteLine("Studio page layout, frozen verdicts, file round trip, missing fields and tamper guard passed.");
    }
}
