using Ate;
using Ate.Components;
using Ate.Outputs;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void RecordingAxes()
    {
        static byte[] Pack(params double[] values)
        {
            using var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZLibStream(stream,System.IO.Compression.CompressionLevel.Fastest,true))
            using (var writer = new BinaryWriter(zip))
                foreach (double value in values) writer.Write(value);
            return stream.ToArray();
        }
        static string Hash(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        var samples = Pack(2,4,6,8);
        var times = Pack(100,109,121,130);
        var timing = new RecordedTime(Hash([]),DateTimeOffset.UtcNow,times,Hash(times),1,12);
        var captured = new SignalRecord("case","仿真","非等间隔",Hash(samples),Hash([]),4,100,10,
            [new("input","V","voltage","V",1,0)],samples,Hash(samples),timing);
        captured.Check();
        captured.Verify(default);
        var window = new WindowMean("input","average",9,21);
        Check(captured.Means([window],default)["average"] == 4 &&
            (captured with { Timing=null }).Means([window],default)["average"] == 5,
            "use source times for half-open window");
        var series = captured.Read("data/case/input","input",default,null);
        Check(series.HasOriginalTimes && series.Position(2) == 121 && series.Range(109,121) == (1,2),"original timestamps");
        Reject(() => (captured with { PeriodMs=null,Timing=null }).Means([window],default));
        Reject(() => (captured with { Timing=timing with { MaxErrorMs=0 } }).Verify(default));
        var shortRecord = captured with { Count=5,Timing=null };
        Reject(() => shortRecord.Verify(default));
    }

    private static void FieldOrder(string root,VisualProject project,ComponentLibrary library)
    {
        var node=library.Nodes.Single();
        var table=node.Inputs.Single(i => i.Key=="records").Type;
        var result=node.Outputs.Single();
        var cases=result.Type.Field("cases").Type;
        OutputType Reverse(OutputType type) => type with
        {
            Fields=type.Fields!.Reverse().Select(f => f with { Title="新"+f.Title }).ToArray()
        };
        OutputType WithCases(OutputType type) => result.Type with
        {
            Fields=result.Type.Fields!.Select(f => f.Key=="cases" ? f with { Type=type } : f).ToArray()
        };
        var inlet=Reverse(table);
        var output=Reverse(WithCases(Reverse(cases)));
        Check(ComponentRules.SameType(table,inlet) && ComponentRules.SameType(output,result.Type),
            "field keys are independent of captions and order");
        var record=table.Field("Pac");
        foreach (var changed in new[] { record with { Sensitive=true },record with { Public=false },
            record with { Required=false },record with { Nullable=false },
            record with { Type=OutputType.Channel("W") },record with { Type=record.Type with { TimeAxis=false } },
            record with { Type=record.Type with { Version=2 } },record with { Type=OutputType.Basic(OutputKind.Text) } })
            Check(!ComponentRules.SameType(table,table with
            {
                Fields=table.Fields!.Select(f => f.Key==record.Key ? changed : f).ToArray()
            }),"incompatible signal "+changed.Type.Identity);
        Check(!ComponentRules.SameType(table,table with { StableRows=false }) &&
            !ComponentRules.SameType(table,table with { RowKey="mode" }) &&
            !ComponentRules.SameType(table,table with { Fields=table.Fields![..^1] }),"complete row structure");
        var updated=node with
        {
            Inputs=node.Inputs.Select(i => i.Key=="records" ? i with { Type=inlet } : i).ToArray(),
            Outputs=[result with { Type=output }]
        };
        var newer=library with { Version=2,Nodes=[updated] };
        var edited=project.ReplaceLibraries(newer);
        var before=project.Display!.Pages.Single().Views.Single(v => v.View=="table").Binding;
        var after=edited.Display!.Pages.Single().Views.Single(v => v.View=="table").Binding;
        Check(before.Columns!.SequenceEqual(after.Columns!) && edited.ReplaceLibraries(library).Digest()==project.Digest(),
            "upgrading a record keeps the selected columns and exact rollback");
        var image=RunPackage.Open(RunPackage.Publish(root,edited));
        var batch=image.RunAsync(root,"ABCD".Select(c => new StationInput(c.ToString(),"REORDER-"+c)).ToArray(),default).Result;
        Check(batch.Results.All(r => r.Verdict==TestVerdict.Pass && r.State==TestRunState.Completed),
            "run existing frozen rows after field reordering");
        var hidden=WithCases(cases with { Fields=cases.Fields!.Where(f => f.Key!="meanPdc").ToArray() });
        var bad=newer with { Nodes=[updated with { Outputs=[result with { Type=hidden }] }] };
        try { bad.Validate(); throw new Exception("template accepted missing output field"); }
        catch (InvalidDataException e) { Check(e.Message.Contains("meanPdc"),"identify stale template column "+e.Message); }
    }

    internal static void Efficiency(string root,string[] args)
    {
        var plan = new PcsPlan().SimulateMissing(34);
        var one = EfficiencyLibrary.Example(plan);
        one.Validate();
        var library = one.Libraries!.Single().Content;
        FieldOrder(root,one,library);
        var libraryPath = Path.Combine(root,"pcs.atelib");
        library.Save(libraryPath);
        var text = File.ReadAllText(libraryPath);
        Check(!text.Contains("T34-") && !text.Contains("PcsPlan") && !text.Contains("Capture") &&
            !text.Contains("initialCases") && text.Contains("Ratio") && text.Contains("meanPdc"),"only declarative resources");
        var voltage = ComponentAuthor.Extract(VisualExamples.LoadSweep(),["test"],"bench",1,"voltage","电压检查");
        var mixed = EfficiencyLibrary.Example(plan,true).Reference(voltage.Library);
        var supply = new Block("supply",BlockKind.Constant,"参考电压",Value:5.01,Unit:"V");
        var meter = ComponentAuthor.Instance(mixed,"bench","voltage","test",bindings:[new("input1","supply")]);
        mixed = mixed with { Blocks=[mixed.Blocks[0],supply,meter,mixed.Blocks[1]] };
        File.Move(libraryPath,libraryPath+".removed");
        var path = RunPackage.Publish(root,mixed);
        var package = RunPackage.Open(path);
        Check(package.Visual!.Pcs == null && package.Operation.Order == "ABCD" &&
            package.Visual.Blocks.All(b => b.Kind != BlockKind.Inspection),"standalone mixed flow");
        var stationInputs = "ABCD".Select(c => new StationInput(c.ToString(),"POWER-"+c)).ToArray();
        var events = new System.Collections.Concurrent.ConcurrentQueue<NodeEvent>();
        var batch = package.RunAsync(root,stationInputs,default,reading:events.Enqueue).GetAwaiter().GetResult();
        var expected = Findings(plan,34).Select(f => f.Value!.Value).ToArray();
        foreach (var run in batch.Results)
        {
            var key = new RunKey(batch.Id,run.StationRunId);
            var record = new RunArchive(root).ReadAsync(key).Result;
            Check(run.State == TestRunState.Completed && run.Verdict == TestVerdict.Pass && record.ReportVerified &&
                record.IntegrityVerified,"mixed package " + run.State + " " + run.Verdict + string.Join(" ",run.Errors));
            var calls = run.Steps.Where(s => s.Outputs.GetValueOrDefault("clause")?.Text == "34").ToArray();
            Check(calls.Length == 2 && calls[0].Invocation.InvocationId != calls[1].Invocation.InvocationId,"separate invocations");
            foreach (var step in calls)
            {
                var numbers = ComponentLine.Read(step.Outputs).Select(l => l.Number).ToArray();
                Check(expected.Length == 26 && numbers.Select(n => n!.Value).SequenceEqual(expected),"exact 26 numeric values");
            }
            var live = new VisualOutputs(mixed,run.DutId);
            foreach (var e in events.Where(e => e.Station == run.StationId)) live.Observe(e);
            foreach (var frame in new[] { VisualOutputs.Frame([live]),VisualOutputs.History(record) })
            {
                foreach (var station in new[] { "initial","retest" })
                {
                    var result = frame.Snapshots.Single(s => s.Identity.Instance == station && s.Identity.Output == "result");
                    var row = result.Root.Field("cases").Row("T34-02");
                    Check(result.Root.Field("chargeMax").Field("source").Value!.Text == "T34-02" &&
                        result.Root.Field("dischargeMax").Field("source").Value!.Text == "T34-05" &&
                        Math.Abs(row.Field("meanPdc").Value!.Number-97.097) < 1e-10,"winning sources and mean");
                    foreach (var field in new[] { "Pac","Pdc","Paux" })
                    {
                        var reference = row.Field(field).Value!.Text!;
                        var series = result.ReadSeries(reference,default);
                        Check(series.Count == 3000 && series.Unit == "kW" && series.Range(180000,210000) == (900,1050) &&
                            series.Position(960) == 192000 && reference.StartsWith(station+"Cases/") &&
                            (!frame.Historical || series.Invocation(960) == result.Identity.Invocation),"time, source and invocation");
                        if (field == "Pdc") Check(Math.Round(series[960],3) == 97.189,"192 s cursor");
                    }
                    Reject(() => result.ReadSeries("other/T34-02/Pdc",default));
                }
            }
            var report = HistoryReport.Build(ReportTemplate.Default,key,record);
            Check(report.Clauses is [{ Clause:"34",Executions:2, Verdict:TestVerdict.Pass }] &&
                report.Html().Contains("执行 2 次"),"one clause and two executions");
            Check(report.Pages.SelectMany(p => p).Count() == 53 && ScriptBench.Rows(run).Length == 53,"report and runtime rows");
        }
        EfficiencyFaults(root);
        RecordingAxes();
        var node = library.Nodes.Single();
        var rules = node.Conditions!;
        var invalid = rules with { Limits=rules.Limits[1..] };
        Reject(() => (library with { Nodes=[node with { Conditions=invalid }] }).Validate());
        Reject(() => (library with { Nodes=[node with { Conditions=rules with { Windows=[new("absent","meanPac",0,1)] } }] }).Validate());
        Console.WriteLine("Declarative efficiency and meter interleaved at four stations, two invocations and 26 exact readings per call passed");
    }
}
