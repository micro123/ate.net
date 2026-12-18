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
    private static void Loaded(TestSession ui, Func<bool> ready)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && clock.ElapsedMilliseconds < 8000) ui.Pump(10);
        ui.WaitForIdle();
        Check(ready(),"timed out reading public channels");
    }

    internal static void Pages(string root, string[] args)
    {
        PageRoundTrip(root,args);
        RunnerPages(root,args);
        CheckRawPageCatalog();
        var port = new OutputPort("initial","result","同名",ResultRecord.PublicType());
        var second = port with { Instance = "repeat" };
        var ports = new[] { port,second };
        var table = PageView.Create("grid","条件",port,
            ViewSelection.For(port,"rows",columns:["id","mode","volts"]),0,0,"table",6,5);
        var channel = ViewSelection.For(port,"rows.signal",rows:[new("rows","grid")],window:new(180,210,"s"));
        var line = PageView.Create("line","通道",port,channel,0,5,"trend",12,3);
        var cursor = PageView.Create("cursor","游标",port,channel with { Window=null },6,0,"cursor");
        var fixedView = PageView.Create("fixed","固定输出",port,ViewSelection.For(port,"rows.volts",rows:[new("rows",Fixed:"A")]),
            9,0,"reading");
        var peak = PageView.Create("peak","峰值 \" } Button {",port,ViewSelection.For(port,"peak"),6,2,"reading",6,3);
        var page = new ViewPage("demo","工作台",[table,line,cursor,fixedView,peak]);
        page.RequireValid(ports);
        void Invalid(PageView old,PageView bad,string issue)
        {
            var badPage = page with { Views = page.Views.Select(v => v == old ? bad : v).ToArray() };
            Check(badPage.Check(ports).Any(e => e.View == bad.Id && e.ToString().Contains(issue)),
                $"expected {issue} for {bad.Id}");
        }
        Invalid(line,line with { Binding=channel with { Source=second.Address() } },"grid");
        Invalid(line,line with { Binding=channel with { Source=port.Address("B") } },"grid");
        Invalid(line,line with { Binding=channel with { Rows=[new("rows","line")] } },"循环");
        Invalid(line,line with { Binding=channel with { Rows=null } },"行键");
        Invalid(line,line with { Binding=channel with { Window=new(1,2,"#") } },"时基");
        Invalid(line,line with { View="table" },"不能绑定");
        Invalid(table,table with { Bounds=new(0,0,2,2) },"至少");
        Invalid(peak,peak with { Bounds=new(0,2,6,3) },"重叠");
        Invalid(cursor,cursor with { Bounds=new(10,0,3,2) },"超出");
        Invalid(table,table with { Binding=table.Binding with { Columns=[new("code",channel.Expected)] } },"code");
        Invalid(cursor,cursor with { Binding=cursor.Binding with { Expected=channel.Expected with { Unit="W" } } },"实际");
        Reject(() => ViewSelection.For(port,"rows.code"));
        Reject(() => ViewTemplate.Extract("bad","缺表",page,["line"],ports,out _));
        var reusable = ViewTemplate.Extract("pair","联动",page,["line","grid"],ports,out var inputs);
        var reassigned = reusable.Insert(new("p","复测",[]),"copy",0,0,
            inputs.ToDictionary(k => k.Key,k => second.Address()),ports);
        Check(reassigned.Views.All(v => v.Binding.Source.Instance == "repeat") &&
            reassigned.Views[1].Binding.Rows![0].SelectedBy == reassigned.Views[0].Id,"local IDs in templates");
        Reject(() => reusable.Insert(page,"bad",0,0,new Dictionary<string,OutputAddress>(),ports));
        Reject(() => (reusable with { Views=reassigned.Views }).Validate());
        CheckAsyncViews(port,ports,page,args);
        Console.WriteLine("Page diagnostics, cross-source rejection, templates, shared cursors and cancellation passed");
    }

    private static void CheckRawPageCatalog()
    {
        var ports = Enumerable.Range(0, 4096).Select(i =>
            new OutputPort("source"+i, "result", "电压", OutputType.Basic(OutputKind.Number,"V"))).ToArray();
        var pages = OutputCatalog.RawPages(ports);
        int passes = 0;
        IEnumerable<OutputPort> ReadPorts()
        {
            passes++;
            foreach (var port in ports) yield return port;
        }
        ViewPage.RequireValid(pages,ReadPorts());
        Check(pages.Length == ports.Length && passes == 1, "validate all raw pages with a single port index");
        Reject(() => ViewPage.RequireValid(pages,ports[..^1]));
    }

    private static void CheckAsyncViews(OutputPort port,OutputPort[] ports,ViewPage page,string[] args)
    {
        var original = Fields(("peak",OutputCell.Measure(5,"V",TestVerdict.Pass,"A")),
            ("rows",TestValue.List([RowValue("A",4.99),RowValue("B",5,"输出")])),("internalOnly",TestValue.String("hidden")));
        var key = Identity();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var canceled = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        int reads = 0;
        OutputSnapshot Create(OutputIdentity id,double bump=0) =>
            new(id,ResultRecord,original,TestVerdict.Pass,read:(reference,token) =>
            {
                if (Interlocked.Increment(ref reads) == 1)
                {
                    using var subscription = token.Register(canceled.Set);
                    started.Set();
                    release.Wait(5000);
                    stopped.Set();
                }
                var samples = new double[3000];
                samples[960] = bump + (reference == "A/u" ? 2 : 5);
                return MeasurementSeries.FromSamples(reference,"通道","V",samples,200,token:token);
            });
        var first = Create(key);
        var b = Create(key with { Station="B",Run=Guid.NewGuid() },2);
        var frame = new OutputFrame(key.Batch,[first,b,Create(key with { Instance="repeat" },7)]);
        Reject(() => new OutputFrame(Guid.NewGuid(),[first]));
        Reject(() => new OutputFrame(key.Batch,[first,Create(key with { Run=Guid.NewGuid() })]));
        Reject(() => new OutputFrame(key.Batch,[first,first]));
        OutputCanvas canvas = null!;
        using var ui = TestSession.Start("联动",() => canvas = new(page,ports),1080,680,backend:BackendKind.Offscreen,initialize:app => app.Theme = Ate.Runner.RunnerTheme.Value);
        using var lifetime = canvas;
        canvas.Show(frame,"A");
        var table = canvas.View("grid");
        var plot = canvas.View("line");
        var point = canvas.View("cursor");
        var fixedCell = canvas.View("fixed");
        Check(fixedCell.Text.Contains("固定 A") && fixedCell.Text.Contains("4.99 V") &&
            plot.Text.Contains("请选择工况") && reads == 0 && table.Table.ColumnDefinitions!.Count == 3,"fixed and projected");
        table.SelectRow("A");
        Loaded(ui,() => started.IsSet);
        table.SelectRow("B");
        Loaded(ui,() => !canvas.Loading && canceled.IsSet);
        release.Set();
        Loaded(ui,() => stopped.IsSet);
        Check(reads == 2,"one read per snapshot channel " + reads);
        canvas.Move("line",960);
        ui.WaitForIdle();
        Check(point.Text.Contains("5 V") && plot.Plot.First == 900 && plot.Plot.Last == 1050 &&
            plot.Tag.Text == "5 V" && plot.CursorText.Text == "游标  192 s","current B and raw cursor " + point.Text);
        table.Table.SortBy("volts",DataGridSortDirection.Ascending);
        Check(table.Selected == "B" && reads == 2,"sort preserves key");
        table.Filter = "输入";
        Check(table.Selected == null && plot.Text.Contains("请选择工况") && !plot.Chart.Visible &&
            fixedCell.Text.Contains("4.99 V") && first.Verdict == TestVerdict.Pass,"filter is a projection");
        canvas.Locate("grid",["B"]);
        Check(table.Keys.SequenceEqual(["B"]),"temporary location");
        canvas.Locate("grid",null);
        Check(table.Keys.SequenceEqual(["A"]) && table.Filter == "输入","restore prior filter");
        table.SelectRow("A");
        canvas.Show(frame,"B");
        Check(!plot.Chart.Visible && table.Selected == null && table.Filter == "","station reset");
        table.SelectRow("B");
        Loaded(ui,() => !canvas.Loading);
        canvas.Move("line",960);
        Check(point.Text.Contains("7 V"),"station B " + point.Text);
        canvas.Show(new OutputFrame(key.Batch,[first], [("A","initial")]),"A");
        Check(canvas.View("peak").Text.Contains("上次完成") && canvas.View("peak").Text.Contains(key.Invocation.ToString("N")[..8]),
            "last completed marker");
        var again = key with { Invocation=Guid.NewGuid(),Revision=2 };
        canvas.Show(new OutputFrame(key.Batch,[first,Create(again)],historical:true),"A");
        Check(canvas.Source("grid")!.Identity == again,"latest invocation");
        canvas.Pin("initial",key.Invocation);
        Check(canvas.Source("grid")!.Identity == key && canvas.Source("peak")!.Identity == key,"historical invocation");
        table.SelectRow("B");
        Loaded(ui,() => !canvas.Loading);
        if (args.Contains("--capture")) OutputPicture(ui,"linked");
        canvas.Show(new OutputFrame(Guid.NewGuid(),[]),"A");
        Check(!plot.Chart.Visible && !fixedCell.Text.Contains("4.99") && point.Text.Contains("等待数据"),"clear batch");
    }
}
