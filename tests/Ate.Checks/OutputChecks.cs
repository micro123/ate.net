using Ate;
using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static TestValue Fields(params (string Key, TestValue Value)[] fields) =>
        TestValue.Record(fields.ToDictionary(p => p.Key, p => p.Value));

    private static readonly OutputType ReadingsTable = new("lab", "conditions", 1, OutputKind.Table)
    {
        RowKey = "id", StableRows = true,
        Fields = [
            new("id", "记录号", OutputType.Basic(OutputKind.Identifier)),
            new("mode", "方向", OutputType.Basic(OutputKind.Choice) with { Choices = ["输入","输出"] }),
            new("volts", "电压", OutputType.Basic(OutputKind.Number, "V"), Nullable:true),
            new("signal", "采样", OutputType.Channel("V")),
            new("memo", "备注", OutputType.Basic(OutputKind.Text), Required:false),
            new("code", "维护码", OutputType.Basic(OutputKind.Text), Sensitive:true)
        ]
    };
    private static readonly OutputType ResultRecord = new("lab", "example", 1, OutputKind.Record)
    {
        Fields = [
            new("peak", "峰值", OutputType.Reading("V", new(4.95))),
            new("rows", "工况", ReadingsTable),
            new("internalOnly", "内部字段", OutputType.Basic(OutputKind.Text), Public:false)
        ]
    };
    private static TestValue RowValue(string key, double? sample = null, string mode = "输入") =>
        Fields(("id", TestValue.String(key)), ("mode", TestValue.String(mode)),
            ("volts", sample == null ? TestValue.Null : TestValue.Numeric(sample.Value,"V")),
            ("signal", TestValue.String(key + "/u")), ("code", TestValue.String("private")));
    private static OutputIdentity Identity(string instance = "initial") =>
        new(Guid.NewGuid(), Guid.NewGuid(), "A", instance, "result", Guid.NewGuid(), 1);

    private static void LegacyEvidence(string root,string folder)
    {
        var templates = Directory.GetFiles(folder,"*.atereport");
        Check(templates.Length >= 3,"legacy templates");
        foreach (var path in templates)
        {
            string saved = Path.Combine(root,"legacy",Path.GetFileName(path));
            ReportTemplate.Open(path).Save(saved);
            Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(saved)),"byte-identical report template");
        }
        var archive = new RunArchive(Path.Combine(folder,"archive"));
        var results = archive.SearchAsync("").Result;
        Check(results.Rows.Length >= 6 && results.Unavailable == 0,"legacy runs");
        foreach (var row in results.Rows)
        {
            var record = archive.ReadAsync(row.Key).Result;
            var snapshot = record.Snapshot!;
            Check(record.IntegrityVerified && record.ReportVerified && snapshot.Schema == 1,"old archive integrity");
            Check(snapshot.Pcs == null || record.Run.Inputs["pcsMethod"].Text == "PCS-2023.2","method identity");
            var report = HistoryReport.Build(ReportTemplate.Open(Path.Combine(folder,snapshot.Name+".atereport")),row.Key,record);
            Check(File.ReadAllText(Path.Combine(folder,row.Key.Run.ToString("N")+".html")) == report.Html(),"exact old report");
        }
        Console.WriteLine($"Preserved {templates.Length} independent templates and regenerated {results.Rows.Length} identical archive reports");
    }

    internal static void Outputs(string root, string[] args)
    {
        if (args.FirstOrDefault(a => a.StartsWith("--baseline=")) is { } folder)
        {
            var files = Directory.GetFiles(folder["--baseline=".Length..], "*.atevis");
            Check(files.Length >= 4, "pre-change baselines");
            foreach (var path in files)
            {
                var original = VisualProject.Read(path);
                var image = RunPackage.Open(Path.ChangeExtension(path,null)+"-v1.atepkg");
                string saved = Path.Combine(root,"legacy",original.Name+".atevis");
                original.Save(saved);
                string published = RunPackage.Publish(Path.Combine(root,"legacy"), original);
                Check(File.ReadAllBytes(saved).SequenceEqual(File.ReadAllBytes(path)) &&
                    File.ReadAllBytes(published).SequenceEqual(File.ReadAllBytes(Path.ChangeExtension(path,null)+"-v1.atepkg")) &&
                    original.Digest() == image.Digest, "byte-identical " + original.Name);
            }
            Console.WriteLine($"Preserved {files.Length} original project and package pairs");
            string baseline = folder["--baseline=".Length..];
            if (Directory.Exists(Path.Combine(baseline,"archive"))) LegacyEvidence(root,baseline);
        }
        var hidden = new OutputField("secret","内部",OutputType.Basic(OutputKind.Text),Sensitive:true);
        Reject(() => ViewCatalog.Match(ResultRecord with { Fields = [hidden] }));
        Reject(() => (ReadingsTable with { RowKey = "code" }).Validate());
        Reject(() => ViewCatalog.CheckPublicTypes(ResultRecord with { DefaultView = "cycle" }));
        Reject(() => ViewCatalog.Match(OutputType.Basic(OutputKind.Number,"V"), "trend"));
        Reject(() => ViewCatalog.Match(OutputType.Reading("V", new(4.95)), "gauge"));
        Reject(() => ViewCatalog.Match(OutputType.Basic(OutputKind.Text), version:2));
        Reject(() => new OutputSnapshot(Identity(), ReadingsTable, TestValue.List([RowValue("A"), RowValue("A")])));
        Reject(() => new OutputSnapshot(Identity(), OutputType.Basic(OutputKind.Number,"V"), TestValue.Numeric(1,"W")));
        Reject(() => new OutputSnapshot(Identity(), OutputType.Reading("A"), OutputCell.Measure(null,"A",TestVerdict.Pass)));
        Reject(() => MeasurementSeries.FromSamples("x", "采样", "V", [1,2], 10, timestampsMs:[1,1]));
        var times = MeasurementSeries.FromSamples("x", "采样", "V", [1,2,3,4], 10, timestampsMs:[0,9.13,23,29]);
        Check(times.Range(9,23) == (1,2) && times.Range(10,22) == (-1,-1), "original timestamps");
        var limits = MeasurementSeries.FromSamples("x", "采样", "V", [-double.MaxValue, double.MaxValue]);
        Check(times.Min == 1 && times.Max == 4 && times.Mean == 2.5 &&
            limits.Min == -double.MaxValue && limits.Max == double.MaxValue && limits.Mean == 0,
            "scaled extrema and mean in measurement traces");
        var raw = new double[3000];
        raw[960] = 5;
        var series = MeasurementSeries.FromSamples("sample", "波形", "V", raw, 200);
        raw[960] = -10;
        Check(series[960] == 5 && series.Range(180000,210000) == (900,1050), "sampling independence");
        int reads = 0;
        var value = Fields(("peak",OutputCell.Measure(5,"V",TestVerdict.Pass,"A")),
            ("rows", TestValue.List([RowValue("A",0), RowValue("B",mode:"输出")])), ("internalOnly",TestValue.String("hidden")));
        var result = new OutputSnapshot(Identity(), ResultRecord, value, read: (_,_) => { reads++; return series; });
        Check(result.Root.Type.Fields!.Length == 2 && !result.Root.Value!.Fields.ContainsKey("internalOnly") &&
            result.Root.Type.Field("rows").Type.Fields!.Length == 5, "projection hides system fields");
        Reject(() => result.Root.Field("internalOnly"));
        var rows = result.Root.Field("rows");
        Check(!rows.Row("A").Value!.Fields.ContainsKey("code") && !rows.Row("A").Field("memo").HasValue &&
              rows.Row("A").Field("memo").Value == null && rows.Row("B").Field("volts").Value == TestValue.Null,
            "absent vs null vs private");
        Check(OutputText.Format(rows.Row("A").Field("volts")) == "0 V" &&
            OutputText.Format(rows.Row("B").Field("volts")) == "—", "zero and null");
        Check(OutputText.Format(new(ReadingsTable,TestValue.List([]))) == "暂无记录" &&
            result.Root.Field("peak").Type.Limits!.Describe("V") == "≥ 4.95 V", "empty, one-sided limits");
        Check(reads == 0 && result.ReadSeries("A/u",default).Count == 3000 && reads == 1, "lazy read");
        Reject(() => result.ReadSeries("hidden",default));
        Check(reads == 1, "hidden reader never called");
        try { ResultRecord.Port("original").Validate(result.Root.Value!); throw new Exception("projection used for execution"); }
        catch (TestPlanException) { }
        CheckOutputViews(result, series, args);
        Console.WriteLine("Output validation, projection, stable row keys, visibility and time axes passed");
    }

    private static void CheckOutputViews(OutputSnapshot result, MeasurementSeries series, string[] args)
    {
        OutputView view = null!;
        using var ui = TestSession.Start("公开数据", () => view = new(), 800, 480, backend: BackendKind.Offscreen, initialize: app => app.Theme = Ate.Runner.RunnerTheme.Value);
        OutputCell Cell(OutputKind kind, TestValue value) => new(OutputType.Basic(kind), value);
        var voltage = OutputType.Reading("V",new(4.95,5.05)) with { DisplayRange = new(0,6) };
        var samples = OutputType.Readings("V", new(4.95,5.05));
        var trace = new MeasurementSeries("v","电压","V",[4.95,5,4.94],limits:new(4.95,5.05),
            verdicts:[TestVerdict.Pass, TestVerdict.Pass, TestVerdict.Fail]);
        OutputCell[] examples = [
            new(OutputType.Basic(OutputKind.Number,"A"), TestValue.Numeric(0,"A")),
            new(voltage,OutputCell.Measure(4.98,"V",TestVerdict.Pass,"A")),
            Cell(OutputKind.Boolean,TestValue.Bool(false)), result.Root.Field("rows").Row("A").Field("mode"),
            Cell(OutputKind.Status,TestValue.String("就绪")), Cell(OutputKind.Verdict,TestValue.String("Indeterminate")),
            Cell(OutputKind.Text,TestValue.String("观察记录")), Cell(OutputKind.Identifier,TestValue.String("A-42")),
            Cell(OutputKind.Timestamp,TestValue.String("2026-12-16T12:13:14.0000000+08:00")),
            new(OutputType.Basic(OutputKind.Duration,"s"),TestValue.Numeric(3,"s")),
            Cell(OutputKind.Progress,Fields(("done",TestValue.Numeric(2)),("total",TestValue.Numeric(3)))),
            result.Root, new(OutputType.Basic(OutputKind.List) with { Element=OutputType.Basic(OutputKind.Text) },
                TestValue.List([TestValue.String("甲"),TestValue.String("乙")])), result.Root.Field("rows"),
            new(samples,TestValue.String("v")), result.Root.Field("rows").Row("A").Field("signal"),
            Cell(OutputKind.Evidence,Fields(("name",TestValue.String("曲线")),("type",TestValue.String("波形")),
                ("integrity",TestValue.String("已校验")),("source",TestValue.String("工况 A"))))
        ];
        Check(examples.Select(c => c.Type.Kind).Order().SequenceEqual(Enum.GetValues<OutputKind>()),"all public types");
        int count = 0;
        foreach (var cell in examples)
        {
            var t = cell.Type;
            t.Project(cell.Value!);
            var choices = ViewCatalog.Choices(t);
            Check(choices.DistinctBy(v => v.Key).Count() == choices.Count && ViewCatalog.Match(t) == choices[0],
                "deterministic default " + t.Kind);
            foreach (var option in choices)
            {
                var input = new ViewContent(t.Key,cell,option.Key,Series:t.TimeAxis ? series : trace,Cursor:1);
                view.Show(input);
                ui.WaitForIdle();
                Check(!view.Empty.Visible && view.Heading.Text == t.Key,"visible " + t.Kind + " " + option.Key);
                if (option.Key is "dial" or "linear")
                    Check((option.Key == "dial" ? (MeasurementValue)view.Dial : view.Linear).DisplayText == "4.980 V",
                        "quality and unit " + option.Name);
                view.Show(input with { Cell = new(t,null,"等待数据"), Series = null });
                ui.WaitForIdle();
                Check(!view.Chart.Visible && !view.Instrument.Visible && !view.Reading.Visible &&
                    view.Text.Contains("等待数据"),"empty " + t.Kind + " " + option.Key + " " + view.Text);
                count++;
            }
        }
        view.Show(new("检测结果",result.Root));
        view.SelectRow("rows");
        view.Open();
        view.SelectRow("A");
        view.Table.SortBy("volts", DataGridSortDirection.Descending);
        Check(view.Selected == "A", "selection survives sort");
        view.Filter = "输出";
        ui.WaitForIdle();
        Check(view.Selected == null && view.Keys.SequenceEqual(["B"]),"clear filtered selection " + view.Selected + " keys=" + string.Join(",",view.Keys) + " filter=" + view.Filter + " " + view.Text);
        view.SelectRow("B");
        view.Open();
        view.SelectRow("signal");
        view.ChannelOpened += cell => view.CompleteChannel(cell, series);
        view.Open();
        Check(view.Chart.Visible && view.Plot.Last == 2999,"open nested public waveform");
        view.Back();
        view.Back();
        Check(view.Filter == "输出" && view.Selected == "B","nested return");
        view.Show(new("数据",new(ReadingsTable.PublicType(),TestValue.List([]))));
        Check(view.Empty.Text == "暂无记录" && view.Table.Visible && view.Table.ColumnDefinitions?.Count == 5,
            "retain empty table headers");
        view.Show(new("峰值",new(OutputType.Reading("V",new(4.95)),
            OutputCell.Measure(null,"V",TestVerdict.Indeterminate,"B","未采样"))));
        Check(view.Text.Contains("未采样") && view.Text.Contains("≥ 4.95 V") && view.Reading.Text == "—",
            "no invented upper bound or missing number");
        view.Show(new("工况电压",result.Root.Field("rows").Row("A").Field("signal"),
            Series:series,Cursor:960,First:900,Last:1050));
        ui.WaitForIdle();
        Check(view.Plot.First == 900 && view.Plot.Last == 1050 && view.Tag.Text == "5 V" &&
            view.CursorText.Text == "游标  192 s","render original sample and inclusive endpoints");
        if (args.Contains("--capture")) OutputPicture(ui,"channel");
        Console.WriteLine($"Created {count} view combinations over {examples.Length} public types, with values and missing data");
    }

    private static void OutputPicture(TestSession ui, string name)
    {
        ui.WaitForIdle();
        using var output = File.Create($"build/validation/data-view-{name}.png");
        PngImage.Write(output,(int)ui.Window.PixelSize.Width,(int)ui.Window.PixelSize.Height,ui.Screenshot());
    }
}
