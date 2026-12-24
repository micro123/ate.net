using Ate;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private sealed class TestDispatcher(IUiDispatcher ui) : IUiDispatcher
    {
        internal Action? AfterWorkerPost;
        public bool CheckAccess() => ui.CheckAccess();
        public void VerifyAccess() => ui.VerifyAccess();
        public Task<T> InvokeAsync<T>(Func<T> action) => ui.InvokeAsync(action);
        public bool TryPost(Action action)
        {
            bool posted = ui.TryPost(action);
            if (posted && !ui.CheckAccess()) AfterWorkerPost?.Invoke();
            return posted;
        }
    }

    private sealed class PcsWorkspace : IDisposable
    {
        internal VisualDesk Desk = null!;
        internal TestDispatcher Dispatcher = null!;
        internal TestSession Ui;
        internal PcsWorkspace(string root, Ate.Controls.DesktopDomains? domains = null,
            BackendKind backend = BackendKind.Offscreen, GraphicsApi graphicsApi = GraphicsApi.Auto)
        {
            Ui = TestSession.Start("PCS", () =>
            {
                Dispatcher = new(Application.Current!.Dispatcher);
                Desk = new(root, Dispatcher) { Domains = domains ?? Ate.Controls.DesktopDomains.Current };
                return Desk.Shell.Root;
            }, 1440, 900, backend: backend, graphicsApi: graphicsApi, initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        }
        public void Dispose() => Ui.Dispose();
        internal ScrollViewer View(string id) => Desk.Shell.Find<ScrollViewer>(id);
        internal Panel Panel(string id) => (Panel)View(id).Content!;
        internal void Click(Control c)
        {
            Ui.WaitForIdle();
            var r = c.WindowBounds;
            Ui.ClickAt(r.X + r.Width / 2, r.Y + r.Height / 2);
            Ui.WaitForIdle();
        }
        internal void Button(string id) => Click(Desk.Shell.Find<Button>(id));
        internal void Choose(string area, string text)
        {
            if (area == "Tabs") StudioNavigation.Reveal(Ui, Desk, text);
            var button = Panel(area).Children.OfType<Button>().Single(b => b.Text == text && b.Visible);
            View(area).BringIntoView(button);
            Click(button);
        }
        internal void Page(string text)
        {
            if (Desk.DebugPanel == null) Choose("Tabs", text);
            else if (Desk.Page != text) Button("DebugView");
            Check(Desk.Page == text, text + " " + Desk.Status);
        }
        internal void Section(string text)
        {
            var button = Panel("Tools").Children.OfType<Grid>().SelectMany(g => g.Children)
                .OfType<Button>().Single(b => b.Text == text);
            View("Tools").BringIntoView(button);
            Click(button);
        }
        internal void Open(string path)
        {
            Desk.Choose = () => path;
            Button("Open");
            Check(Desk.Project.Name == VisualProject.Read(path).Name, Desk.Status);
        }
        internal void Capture(string name)
        {
            Ui.WaitForIdle();
            using var file = File.Create("build/validation/" + name + ".png");
            PngImage.Write(file, (int)Ui.Window.PixelSize.Width, (int)Ui.Window.PixelSize.Height, Ui.Screenshot());
        }
        internal void Wire(string from, string to, bool second)
        {
            var graph = (NodeGraph)View("Board").Content!;
            var camera = graph.CaptureViewState().RootCamera!.Value;
            var area = graph.WindowBounds;
            Point At(string id, float x, float y)
            {
                var p = graph.Data!.Find(id)!.Position;
                return new(area.X + area.Width / 2 + (p.X + x - camera.Center.X) * camera.Zoom,
                    area.Y + area.Height / 2 + (p.Y + y - camera.Center.Y) * camera.Zoom);
            }
            var a = At(from, 146, 38);
            var b = At(to, 0, second ? 58 : 38);
            Ui.Drag(a.X, a.Y, b.X, b.Y, steps: 10);
            Ui.WaitForIdle();
        }
    }

    private static void CalculatorUi(string root)
    {
        using var app = new PcsWorkspace(root);
        var desk = app.Desk;
        void Add(string label) => app.Choose("Tools", label);
        Add("数值常量");
        Add("数值常量");
        Add("相减");
        Check(desk.Project.Blocks[^1] is { Kind: BlockKind.Subtract, Input: "n2", InputB: null }, "new expression " + desk.Status);
        app.Page("数据流");
        app.Wire("n1", "n3", true);
        Check(desk.Project.Blocks[^1].InputB == "n1", "connect B " + desk.Status);
        var data = ((NodeGraph)app.View("Board").Content!).Data!;
        Check(data.Edges.Count == 2 && data.Edges.Any(x => x.To.PortId == "inB"), "independent inputs");
        app.Page("测试序列");
        desk.Select("n3");
        app.Ui.WaitForIdle();
        var operation = app.Panel("Inspector").Children.OfType<ComboBox>().First();
        operation.SelectedIndex = 0;
        app.Ui.WaitForIdle();
        Add("报告数值");
        Check(desk.Project.Blocks[2] is { Kind: BlockKind.Add, Title: "相加", InputB: "n1" }, "switch operator without rewiring");
        Check(desk.Project.Blocks[^1] is { Kind: BlockKind.Report, Input: "n3" }, "report source");
        app.Button("Run");
        Check(desk.Pending.Wait(10000), "calculator simulation");
        app.Ui.WaitForIdle();
        Check(desk.Status.Contains("待复核"), desk.Status);
        desk.Select("n1");
        app.Ui.WaitForIdle();
        app.Choose("Inspector", "删除节点");
        Check(desk.Project.Blocks.Length == 4 && desk.Status.Contains("仍使用"), "prevent dangling B " + desk.Status);
    }

    private static void SelectionUi(string root, string[] args)
    {
        using var app = new PcsWorkspace(root);
        var desk = app.Desk;
        app.Page("检测方案");
        app.Choose("Board", "PCS · 出厂检验");
        Check(desk.Project.Blocks.Length == 7, "factory selection " + desk.Status);
        var search = app.Panel("Tools").Children.OfType<TextBox>().Single();
        search.Text = "效率";
        app.Ui.WaitForIdle();
        var row = app.Panel("Board").Children.OfType<Grid>().Single(r => r.Visible);
        app.Click(row.Children[0]);
        Check(desk.Project.Blocks.Length == 8 && desk.Project.Blocks[^1].Values == "34", "add clause " + desk.Status);
        app.Button("Undo");
        Check(desk.Project.Blocks.Length == 7, "undo clause");
        app.Panel("Tools").Children.OfType<TextBox>().Single().Text = "";
        app.Panel("Inspector").Children.OfType<ComboBox>().First().SelectedIndex = 0;
        app.Choose("Inspector", "按表 19 重新选项");
        Check(desk.Project.Blocks.Length == 56 && desk.Project.Pcs!.Factory == false, "select type " + desk.Status);
        app.View("Inspector").VerticalOffset = 0;
        if (args.Contains("--capture")) app.Capture("pcs-plan");
        app.Button("Save");
        var digest = desk.Project.Digest();
        app.Button("New");
        app.Open(Path.Combine(root, "visual", "PCS-Factory.atevis"));
        Check(desk.Project.Digest() == digest, "reopen edited plan");
        app.Page("检测方案");
        app.Section("工况表");
        app.Choose("Tools", "＋  自定义工况");
        Check(desk.Project.Pcs!.Cases.Length == 1, "custom case " + desk.Status);
        app.Button("Undo");
        app.Button("New");
        app.Page("检测方案");
        app.Choose("Board", "PCS · 效率与损耗仿真");
        PcsCase[] Rows() => desk.Project.Pcs!.Cases;
        Check(Rows().Length == 15 && Rows().All(c => c.Capture != null), "demo " + desk.Status);
        app.Choose("Board", "查看复算结果");
        if (args.Contains("--capture")) app.Capture("pcs-cases");
        app.Choose("Inspector", "复制工况");
        Check(Rows() is { Length: 16 } && Rows()[^1].Capture == null, "case clone");
        app.Choose("Inspector", "删除工况");
        Check(Rows().Length == 15, "remove copy " + desk.Status);
        app.Choose("Inspector", "移除当前记录");
        Check(Rows()[0].Capture == null, "remove record " + desk.Status);
        app.Choose("Tools", "仿真缺失工况");
        Check(desk.Pending.Wait(15000), "fill missing case");
        app.Ui.WaitForIdle();
        Check(Rows()[0].Capture != null, "simulate again " + desk.Status);
        app.Panel("Tools").Children.OfType<ComboBox>().First().SelectedIndex = 1;
        app.Ui.WaitForIdle();
        Check(app.Panel("Board").Children.OfType<TextBlock>().First().Text.Contains("损耗"), "select item");
        app.Section("采集记录");
        string csv = Path.Combine(root, "loss.csv");
        desk.ChooseRecording = _ => csv;
        var previous = Rows()[6].Capture!;
        app.Choose("Inspector", "导出归一化 CSV");
        Check(File.Exists(csv), "CSV export " + desk.Status);
        app.Choose("Inspector", "移除当前记录");
        app.Choose("Inspector", "选择 CSV 文件");
        if (args.Contains("--capture")) app.Capture("pcs-map");
        string good = File.ReadAllText(csv);
        File.WriteAllText(csv, good.Replace("\n200,", "\n0,"));
        void Import()
        {
            app.Choose("Inspector", "校验并导入");
            Check(desk.Pending.Wait(10000), "reading");
            app.Ui.WaitForIdle();
        }
        Import();
        Check(Rows()[6].Capture == null && desk.Status.Contains("错位"), "misaligned " + desk.Status);
        File.WriteAllText(csv, good);
        Import();
        Check(Rows()[6].Capture is { Source: "文件回放", TimeUnit: "ms" } recording &&
            recording.Checksum == previous.Checksum && recording.SourceHash != previous.SourceHash &&
            app.Panel("Board").Children.OfType<WaveformView>().Single().Data != null, "CSV replay " + desk.Status);
        if (args.Contains("--capture")) app.Capture("pcs-recording");
        File.Delete(csv);
        app.Button("Undo");
        Check(Rows()[6].Capture == null, "undo file import");
        string file = Path.Combine(root, "steps.atevis");
        new PcsPlan { Category = "A1" }.SimulateMissing(11).Create("Steps", [11]).Save(file);
        app.Open(file);
        app.Page("检测方案");
        app.Section("时序曲线");
        Check(app.Panel("Board").Children.OfType<CartesianChart>().Single().Data!.Series.Count == 2, "compare step response");
        if (args.Contains("--capture")) app.Capture("pcs-timeline");
        app.Click(app.Panel("Board").Children.OfType<Grid>().First().Children[0]);
        Check(app.Panel("Board").Children.OfType<CartesianChart>().Single().Viewport!.X.Span < 1, "inspect event");
        if (args.Contains("--capture")) app.Capture("pcs-event");
        app.Choose("Board", "返回完整时序");
        app.Choose("Inspector", "复制并编辑时序");
        var fields = app.Panel("Inspector").Children.OfType<TextBox>().ToArray();
        fields[1].Text = "60000";
        app.Choose("Inspector", "添加事件");
        Check(Rows()[^1].Events.Length == 5 && desk.Status.Contains("递增"), "duplicate event " + desk.Status);
        fields[1].Text = "600000";
        fields[2].Text = "80";
        fields[3].Text = "1000";
        app.Choose("Inspector", "添加事件");
        Check(Rows()[^1].Setpoint(600500) == 90 && Rows()[0].Events.Length == 5, "ramp " + desk.Status);
        var delete = app.Panel("Board").Children.OfType<Grid>().Last().Children[0];
        app.View("Board").BringIntoView(delete);
        app.Click(delete);
        app.Choose("Inspector", "删除事件");
        Check(Rows()[^1].Events.Length == 5, "delete event");
        app.Section("判据");
        app.Panel("Tools").Children.OfType<ComboBox>().Last().SelectedIndex = 0;
        app.Ui.WaitForIdle();
        var stats = app.Panel("Inspector").Children.OfType<ComboBox>().Last();
        stats.SelectedIndex = (int)PcsStatistic.Envelope;
        app.Ui.WaitForIdle();
        var panel = app.Panel("Board").Children.OfType<Panel>().Single(p => p.Visible);
        var preview = panel.Children.OfType<Button>().Single(b => b.Text == "预览包络");
        var bounds = panel.Children.OfType<Panel>().Single();
        foreach (var input in bounds.Children.OfType<Grid>()) ((TextBox)input.Children[2]).Text = "102";
        app.Click(preview);
        Check(panel.Children.OfType<CartesianChart>().Single().Data?.Series.Count == 3, "envelope preview " + desk.Status);
        if (args.Contains("--capture")) app.Capture("pcs-bound");
        app.Choose("Inspector", "添加判据");
        Check(Rows()[0].Rules.Single().Bounds.Last().High == 102, "apply envelope " + desk.Status);
        app.Button("Undo");
        Check(Rows()[0].Rules.Length == 0, "undo rule");
        string rig = Path.Combine(root, "faults.atevis");
        new PcsPlan { Category = "A1" }.AddPreset(27).Create("Faults", [27]).Save(rig);
        app.Open(rig);
        app.Page("检测方案");
        app.Section("工况表");
        var jump = app.Panel("Board").Children.OfType<Grid>().SelectMany(g => g.Children).OfType<ComboBox>().Single();
        jump.SelectedIndex = 11;
        app.Ui.WaitForIdle();
        Check(app.Panel("Board").Children.OfType<Grid>().SelectMany(g => g.Children)
            .OfType<Button>().Any(b => b.Text == "T27-170"), "last page of ride conditions");
        if (args.Contains("--capture")) app.Capture("pcs-fault");
        app.Section("试验条件");
        var session = app.Panel("Board").Children.OfType<Grid>().SelectMany(g => g.Children).OfType<TextBox>().ToArray();
        string[] values = ["PCS-100","DUT-01","2025-05-01","示例","试验室","A","B","C","25","45","101",""];
        foreach (var pair in session.Zip(values)) pair.First.Text = pair.Second;
        app.Choose("Board", "保存试验条件");
        Check(desk.Project.Pcs!.Session is { TemperatureC: 25, Model: "PCS-100" }, "save session " + desk.Status);
        if (args.Contains("--capture")) app.Capture("pcs-conditions");
        app.Section("仪器清单");
        var meter = app.Panel("Inspector").Children.OfType<TextBox>().ToArray();
        foreach (var pair in meter.Zip(new[] { "T", "M01", "CAL-TEST", "2025-01-01", "2025-12-31", "0.5" }))
            pair.First.Text = pair.Second;
        app.Choose("Inspector", "添加仪器记录");
        Check(desk.Project.Pcs.Instruments.Single().Serial == "M01", "instrument " + desk.Status);
        app.Button("Undo");
        Check(desk.Project.Pcs.Instruments.Length == 0, "undo instrument");
        CapabilityUi(app,args);
        app.Section("检查证据");
        app.Panel("Board").Children.OfType<TextBox>().First().Text = "校核空载检测";
        app.Panel("Inspector").Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        var proof = Path.Combine(root, "test-evidence.txt");
        File.WriteAllText(proof, "test");
        desk.ChooseEvidence = _ => proof;
        var attach = app.Panel("Board").Children.OfType<Grid>().SelectMany(g => g.Children)
            .OfType<Button>().Single(b => b.Text == "选择附件");
        app.View("Board").BringIntoView(attach);
        app.Click(attach);
        app.Choose("Inspector", "保存检查记录");
        Check(desk.Project.Pcs.Evidence.Single() is { CheckId: "C27-01", Attachment.Content.Length: 4 }, "inspection " + desk.Status);
        File.Delete(proof);
        if (args.Contains("--capture")) app.Capture("pcs-evidence");
        app.Button("Undo");
        Check(desk.Project.Pcs.Evidence.Length == 0, "undo evidence");
        AcquisitionUi(app,root,args);
        PcsReportUi(app,root,args);
        MeasurementsUi(app,root,args);
        PcsBulkUi(app,root,args);
    }
}
