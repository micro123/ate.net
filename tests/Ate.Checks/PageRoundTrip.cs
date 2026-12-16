using Ate;
using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void PageRoundTrip(string root,string[] args)
    {
        var p = ViewExamples.LoadSweep();
        VisualRun.Check(p);
        string path = Path.Combine(root,"pages.atevis");
        p.Save(path);
        var copy = VisualProject.Read(path);
        Check(copy.Digest() == p.Digest() && copy.Display!.Pages.Length == 2 && copy.Schema == 2,"pages roundtrip");
        var page = p.Display!.Pages[1];
        var first = page.Views[0];
        VisualProject Replace(PageView a) => p.WithDisplay(p.Display with { Pages = [page with { Views=[a,..page.Views.Skip(1)] }] });
        var wrong = Replace(first with { Version = 2 });
        wrong.Save(path);
        Reject(() => RunPackage.Publish(root,VisualProject.Read(path)));
        Reject(() => RunPackage.Publish(root,Replace(first with { Binding = first.Binding with { Field="removed" } })));
        Reject(() => RunPackage.Publish(root,Replace(first with { Binding=first.Binding with
            { Expected=first.Binding.Expected with { Unit="A" } } })));
        var renamed = p with { Blocks=p.Blocks.Select(b => b.Id == "test" ? b with { Title="新标题" } : b).ToArray() };
        VisualRun.Check(renamed);
        var file = RunPackage.Publish(root,p);
        string body = File.ReadAllText(file);
        Check(body.Contains("ATE.NET/Visual/2") && body.Contains("\"MinimumRunner\":2"),"minimum Runner");
        File.WriteAllText(path,body.Replace("\"MinimumRunner\":2","\"MinimumRunner\":3"));
        Reject(() => RunPackage.Open(path));
        File.WriteAllText(path,body.Replace("\"Version\":1","\"Version\":2"));
        Reject(() => RunPackage.Open(path));
        var image = RunPackage.Open(file);
        Check(image.Digest == p.Digest() && image.Visual?.Display?.Templates.Length == 1,"frozen design");
        var events = new System.Collections.Concurrent.ConcurrentQueue<NodeEvent>();
        var inputs = "ABCD".Select(c => new StationInput(c.ToString(),"SIM-"+c)).ToArray();
        var batch = image.RunAsync(root,inputs,default,reading:events.Enqueue).GetAwaiter().GetResult();
        var records = batch.Results.Select(r => new RunArchive(root).ReadAsync(new(batch.Id,r.StationRunId)).Result).ToArray();
        Check(records.All(r => r.IntegrityVerified && r.Run.Verdict == (r.Run.StationId == "D" ? TestVerdict.Fail : TestVerdict.Pass)),
            "no change to measurements");
        var live = inputs.Select(input =>
        {
            var ledger = new VisualOutputs(p,input.Serial);
            foreach (var e in events.Where(e => e.Station == input.Id)) ledger.Observe(e);
            return ledger;
        }).ToArray();
        var reading = first.Binding.Source;
        var frames = new[] { VisualOutputs.Frame(live),VisualOutputs.Frame(records.Select(VisualOutputs.Read)) };
        foreach (var frame in frames)
        {
            var d = frame.Find(reading,"D")!;
            var s = d.ReadSeries(d.Root.Value!.Text!,default);
            Check(s.Count == 2 && s[1] == 4.92 && s.Failures == 1 && s.Limits == new LimitRange(4.95,5.05),
                "unchanged formal rules and evidence");
        }
        var record = records.Single(r => r.Run.StationId == "A");
        Reject(() => VisualOutputs.History(record with { IntegrityVerified=false }));
        Reject(() => VisualOutputs.History(record with { Snapshot=renamed }));
        var history = VisualOutputs.History(record);
        Check(history.Find(reading,"D") == null && history.Find(reading,"A")!.Identity.Run == record.Run.StationRunId,
            "history is restricted to its archived station");
        OutputCanvas canvas = null!;
        using var ui = TestSession.Start("负载扫描",() => canvas = new(page,OutputCatalog.For(p)),
            800,520,backend:BackendKind.Offscreen,initialize:app => app.Theme = Ate.Runner.RunnerTheme.Value);
        using var lifetime = canvas;
        canvas.Show(frames[1],"D");
        Loaded(ui,() => !canvas.Loading);
        Check(canvas.View("alerts").Keys.SequenceEqual(["1"]) && canvas.View("latest").Instrument.Value.Text == "4.920 V",
            "alerts and latest");
        canvas.View("readings").SelectRow("0");
        Check(canvas.View("cursor").Reading.Text == "5.010 V" && canvas.View("latest").Instrument.Value.Text == "4.920 V",
            "cursor vs latest");
        canvas.View("alerts").SelectRow("1");
        Check(canvas.Cursor("trace") == 1,"alert seeks trace");
        if (args.Contains("--capture")) OutputPicture(ui,"sweep");
        Console.WriteLine("Frozen Visual/2, explicit upgrades, four-station load sweep and verified history passed");
    }
}
