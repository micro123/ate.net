using Ate;
using Ate.Components;
using Ate.Outputs;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    internal static void Components(string root)
    {
        var baseProject = ViewExamples.LoadSweep();
        var extraction = ComponentAuthor.Extract(baseProject,["test"],"meter.basic",1,"check","电压检查");
        var library = extraction.Library;
        Reject(() => ComponentAuthor.Extract(baseProject,["meter","test"],"meter",1,"bad","设备"));
        var file = Path.Combine(root,"meter.atelib");
        library.Save(file);
        string body = File.ReadAllText(file);
        Check(!body.Contains("\"meter\"") && !body.Contains("LoadSweep") && !body.Contains("\"test\"") &&
            !body.Contains("\"amps\"") && body.Contains("ATE.NET/Library/1"),"template privacy");
        var copy = ComponentLibrary.Read(file);
        Check(library.Pin() == copy.Pin(),"library content id");
        var first = (extraction with { Library=copy }).Apply(baseProject);
        var start = first.Blocks.Single(b => b.Id == "test");
        var second = start with { Id="repeat", Component=start.Component! with
            { Inputs=[..extraction.Bindings,new("low1",Value:TestValue.Numeric(4.85,"V"))] } };
        var both = first with { Blocks=[..first.Blocks[..5],second,..first.Blocks[5..]] };
        var page = both.InsertView(start,new("calls","实例对照",[]),"original",0,0);
        both = both.WithDisplay(both.Display! with { Pages=[..both.Display.Pages,both.InsertView(second,page,"second",0,2)] });
        var another = new VisualProject("Auxiliary",[new("supply",BlockKind.Constant,"电压源",Value:5.04,Unit:"V")]).Reference(copy);
        var check = ComponentAuthor.Instance(another,copy.Id,"check","item",bindings:[new("input1","supply")]);
        another = another with { Blocks=[..another.Blocks,check] };
        var originalImage = RunPackage.Open(RunPackage.Publish(root,baseProject));
        string source = Path.Combine(root,"both.atevis");
        both.Save(source);
        var restored = VisualProject.Read(source);
        Check(restored.Digest() == both.Digest(),"project snapshot");
        File.Move(file,file+".removed");
        var one = RunPackage.Open(RunPackage.Publish(root,restored));
        var two = RunPackage.Open(RunPackage.Publish(root,another));
        var inputs = "ABCD".Select(c => new StationInput(c.ToString(),"SIM-"+c)).ToArray();
        var reference = originalImage.RunAsync(root,inputs,default).Result;
        var events = new System.Collections.Concurrent.ConcurrentQueue<NodeEvent>();
        var batch = one.RunAsync(root,inputs,default,reading:events.Enqueue).Result;
        var aux = two.RunAsync(root,inputs,default).Result;
        Check(aux.Results.All(r => r.State == TestRunState.Completed && r.Verdict == TestVerdict.Pass &&
            ScriptBench.Measurements(r).Single().Value == 5.04),"second project without library");
        foreach (var run in batch.Results)
        {
            var baseline = reference.Results.Single(r => r.StationId == run.StationId);
            int count = run.StationId == "D" ? 2 : 3;
            var key = new RunKey(batch.Id,run.StationRunId);
            var record = new RunArchive(root).ReadAsync(key).Result;
            Check(run.State == TestRunState.Completed && run.Verdict == baseline.Verdict && record.IntegrityVerified &&
                record.ReportVerified,"unchanged branch " + run.StationId + " " + run.State + " " + run.Verdict + string.Join(" ",run.Errors));
            var steps = record.Run.Steps.Where(s => s.Outputs.ContainsKey("component")).ToArray();
            Check(steps.Length == 2*count && steps.All(s => s.Inputs["input1"].Unit == "V" &&
                s.Outputs["digest"].Text == copy.Pin().Digest && s.Invocation.StepPath.Contains("/@call.")) &&
                steps.DistinctBy(s => s.Invocation.InvocationId).Count() == steps.Length,"named inputs and nested call identity");
            var original = ScriptBench.Measurements(baseline);
            var actual = ScriptBench.Measurements(run);
            Check(original.SequenceEqual(actual.Where((m,i) => i >= count*2 || i%2 == 0)),"same measurements and break");
            var history = VisualOutputs.History(record);
            var book = new VisualOutputs(both,run.DutId);
            foreach (var item in events.Where(e => e.Station == run.StationId)) book.Observe(item);
            var ports = OutputCatalog.For(both);
            foreach (var frame in new[] { history, VisualOutputs.Frame([book]) })
            {
                var a = frame.Calls(ports.Single(p => p.Instance == "test" && p.Output == "result").Address(),run.StationId);
                var b = frame.Calls(ports.Single(p => p.Instance == "repeat" && p.Output == "result").Address(),run.StationId);
                Check(a.Count == count && b.Count == count && a[0].Identity.Invocation != b[0].Identity.Invocation &&
                    a[0].Root.Type.Limits!.Low == 4.95 && b[0].Root.Type.Limits!.Low == 4.85 &&
                    a[0].Verdict == baseline.Verdict && b[0].Verdict == TestVerdict.Pass,"independent call frames");
            }
            Check(MeasurementBook.Read(record).Count(s => s.Title == start.Title && s.Count == count) == 2,"separate monitor series");
            var report = HistoryReport.Build(ReportTemplate.Default,key,record);
            Check(report.Pages.SelectMany(p => p).Count() == actual.Length,"one row per reading");
        }
        RawRepeatedCalls(root, both.WithDisplay(null));
        LibraryLimits(root,both,library,body);
        MultipleChecks(root);
        Console.WriteLine("Declarative library, two projects, repeated typed subflows, offline publication and lock/rollback passed");
    }

    private static void RawRepeatedCalls(string root, VisualProject project)
    {
        Check(project.Display == null && project.Schema == 2, "default pages on locked library");
        var address = OutputCatalog.For(project).Single(p => p.Instance == "test" && p.Output == "result").Address();
        var live = new VisualOutputs(project, "RAW-A");
        var observed = new List<(bool Before, Guid Id, OutputFrame Frame)>();
        void Read(NodeEvent e)
        {
            live.Observe(e);
            if (e.Block.Id == "test") observed.Add((e.Before, e.Invocation, VisualOutputs.Frame([live])));
        }
        var batch = VisualRun.Execute(root, project, [new("A", "RAW-A")], default, reading: Read).GetAwaiter().GetResult();
        Check(batch.Results.Single().State == TestRunState.Completed && observed.Count == 6,
            "raw record did not receive three complete pairs of events");
        for (int i = 0; i < observed.Count; i += 2)
        {
            var (before, id, active) = observed[i];
            var (after, finished, frame) = observed[i+1];
            var prior = active.Find(address, "A");
            var current = frame.Find(address, "A")!.Identity;
            Check(before && !after && id == finished && current.Invocation == id && !frame.Previous(current) &&
                (i == 0 ? prior == null : prior != null && prior.Identity.Invocation == observed[i-1].Id &&
                    active.Previous(prior.Identity)), "unmarked or stale previous raw reading");
        }
    }

    private static void MultipleChecks(string root)
    {
        var input = new VisualProject("Recheck",[
            new("source",BlockKind.Constant,"输入",Unit:"V",Value:5.08),
            new("strict",BlockKind.Check,"严格范围",Input:"source",Unit:"V",Low:4.95,High:5.05),
            new("abs",BlockKind.Absolute,"幅值",Input:"strict",Unit:"V"),
            new("wide",BlockKind.Check,"宽范围",Input:"abs",Unit:"V",Low:4.90,High:5.1),
            new("ifPass",BlockKind.IfPass,"复核合格",Input:"wide"),
            new("record",BlockKind.Report,"再读",Parent:"ifPass",Input:"wide",Unit:"V")
        ]);
        var extract = ComponentAuthor.Extract(input,["strict","abs","wide"],"multiple",1,"all","两种范围");
        var project = extract.Apply(input);
        var image = RunPackage.Open(RunPackage.Publish(root,project));
        var batch = image.RunAsync(root,"ABCD".Select(c => new StationInput(c.ToString(),"DUAL-"+c)).ToArray(),default).Result;
        foreach (var run in batch.Results)
        {
            var rows = ScriptBench.Rows(run);
            Check(run.Verdict == TestVerdict.Fail && run.State == TestRunState.Completed &&
                ScriptBench.Measurements(run).Single().Verdict == TestVerdict.Pass && rows.Length == 3 &&
                rows.Count(r => r.Verdict == TestVerdict.Fail) == 1,"component overall vs primary measurement");
            var record = new RunArchive(root).ReadAsync(new(batch.Id,run.StationRunId)).Result;
            Check(MeasurementBook.Read(record).Single(s => s.Key == "item/wide").Failures == 0,"primary on replay");
            var report = HistoryReport.Build(ReportTemplate.Default,new(batch.Id,run.StationRunId),record);
            Check(report.Pages.SelectMany(p => p).Single(r => r.Component == "wide").Verdict == "超限",
                "ordinary component report without a PCS plan");
        }
    }

    private static void LibraryLimits(string root,VisualProject project,ComponentLibrary library,string body)
    {
        var node = library.Nodes[0];
        var newer = library with { Version=2,Nodes=[node with { Title="另一标题" }] };
        Check(project.Review(newer).Changes.Length > 0 && project.Affected(library.Id).Length >= 3,"upgrade impact");
        Check(project.ReplaceLibraries(newer).ReplaceLibraries(library).Digest() == project.Digest(),"exact rollback");
        Reject(() => project.RemoveLibrary(library.Id));
        Reject(() => project.Reference(newer));
        Reject(() => project.ReplaceLibraries(newer with { Version=1 }));
        Reject(() => project.ReplaceLibraries(newer with { Nodes=[node with { Stations=1 }] }));
        Reject(() => project.ReplaceLibraries(newer with { Nodes=[node with { View=null }] }));
        var dependent = library with { Id="meter.ext",Dependencies=[library.Pin()] };
        Reject(() => VisualExamples.LoadSweep().Reference(dependent));
        var linked = project.Reference(dependent);
        Reject(() => linked.ReplaceLibraries(newer));
        Reject(() => linked.ReplaceLibraries(newer with { Dependencies=[dependent.Pin()] }));
        Check(linked.RemoveLibrary(dependent.Id).Digest() == project.Digest(),"remove unused");
        var tmp = Path.Combine(root,"bad.atelib");
        File.WriteAllText(tmp,body.Replace("\"Version\":1","\"Version\":2"));
        Reject(() => ComponentLibrary.Read(tmp));
        File.WriteAllText(tmp,body.Replace("\"Schema\":1","\"Schema\":1,\"Script\":\"run\""));
        Reject(() => ComponentLibrary.Read(tmp));
        void Bad(params Connection[] inputs)
        {
            var bad = project with { Blocks=project.Blocks.Select(b => b.Id == "test" ? b with
                { Component=b.Component! with { Inputs=inputs } } : b).ToArray() };
            Reject(() => RunPackage.Publish(root,bad));
        }
        Bad();
        Bad(new Connection("input1","amps"));
        Bad(new Connection("input1","repeat"));
        Bad(new Connection("input1","meter"),new("low1",Value:TestValue.Numeric(6,"V")));
        Bad(new Connection("input1","meter"),new("high1",Value:TestValue.Numeric(5,"A")));
    }
}
