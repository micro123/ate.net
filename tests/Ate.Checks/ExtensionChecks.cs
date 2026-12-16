using Ate;
using Ate.Components;
using Ate.Harmonics;
using Ate.Controls;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;
using System.Runtime.Loader;

internal static partial class VisualChecks
{
    private sealed class StopSignal(double[] samples,CancellationTokenSource stop) : IReadOnlyList<double>
    {
        public int Count => samples.Length;
        public double this[int index]
        {
            get
            {
                if (index == 1030) stop.Cancel();
                if (index > 2048) throw new Exception("cancellation ignored while projecting bins");
                return samples[index];
            }
        }
        public IEnumerator<double> GetEnumerator() => samples.AsEnumerable().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void SpectrumMath()
    {
        double[] samples = Enumerable.Range(0,4000).Select(i =>
        {
            double x = Math.Tau*i/80;
            return .3+Math.Sqrt(2)*(Math.Sin(x+Math.PI/6)+.03*Math.Sin(3*x-Math.PI/4)+.04*Math.Sin(5*x));
        }).ToArray();
        var signal = new ExtensionSignal("V",0,.25,samples);
        var values = HarmonicAnalysis.Evaluate(signal,50,8,default).Values;
        var converter = new HarmonicTable();
        var bins = converter.ToPublic(values["bins"],default);
        converter.Validate(bins);
        var root = new OutputCell(converter.Type,bins);
        double At(string id,string key) => root.Row(id).Field(key).Value!.Number;
        Check(Math.Abs(values["ratio"].Number-5) < 1e-10 && Math.Abs(At("H1","rms")-1) < 1e-12 &&
            Math.Abs(At("H3","phase")+45) < 1e-9 && Math.Abs(At("H1","phase")-30) < 1e-9 &&
            !root.Row("H4").Field("phase").HasValue && Math.Abs(At("H5","rms")-.04) < 1e-12 &&
            converter.FromPublic(bins,default).Equals(values["bins"]),"known THD, rms, phase and lossless mapping");
        Reject(() => converter.Validate(TestValue.List(bins.Items.Reverse())));
        Reject(() => HarmonicAnalysis.Evaluate(signal,50.01,8,default));
        Reject(() => HarmonicAnalysis.Evaluate(signal,100,20,default));
        Reject(() => HarmonicAnalysis.Evaluate(signal with { Samples=new double[4000] },50,8,default));
        using var stop = new CancellationTokenSource();
        try
        {
            HarmonicAnalysis.Evaluate(signal with { Samples=new StopSignal(samples,stop) },50,8,stop.Token);
            throw new Exception("analysis did not stop");
        }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token && stop.IsCancellationRequested) {}
    }

    internal static void Extensions(string root,string[] args)
    {
        SpectrumMath();
        string store = Path.Combine(root,"extensions");
        var prior = AppContext.GetData("Ate.ExtensionRoot");
        AppContext.SetData("Ate.ExtensionRoot",store);
        int loads = 0;
        void LoadedModule(object? sender,AssemblyLoadEventArgs e)
        {
            if (e.LoadedAssembly.GetName().Name == "Ate.Harmonics" &&
                AssemblyLoadContext.GetLoadContext(e.LoadedAssembly)?.IsCollectible == true)
                Interlocked.Increment(ref loads);
        }
        AppDomain.CurrentDomain.AssemblyLoad += LoadedModule;
        try
        {
            var pin = ExtensionStore.Stage(new HarmonicAnalysis(),store);
            var library = HarmonicLibrary.Create(pin);
            string lib = Path.Combine(root,"demo.atelib");
            library.Save(lib);
            var project = HarmonicLibrary.Example(ComponentLibrary.Read(lib));
            var analysis = project.Blocks[1];
            var second = analysis with { Id="second",Component=analysis.Component! with { Inputs=[
                new("input","other"),new("orders",Value:TestValue.Numeric(5,"count"))] } };
            project = project with { Operator=project.Operator with { Unique=true }, Blocks=[..project.Blocks,project.Blocks[0] with { Id="other",Value=3 },second] };
            string source = Path.Combine(root,"project.atevis");
            project.Save(source);
            string path = RunPackage.Publish(root,project);
            var package = RunPackage.Open(path);
            Check(!File.ReadAllText(path).Contains(".dll") && !File.ReadAllText(path).Contains("HarmonicAnalysis") &&
                !File.ReadAllText(lib).Contains(".dll") && loads == 0,"no executable loading while publishing or browsing");
            File.Delete(lib);
            string module = Path.Combine(store,pin.Digest+".dll");
            string descriptor = Path.Combine(store,pin.Digest+".ateext");
            var bytes = File.ReadAllBytes(module);
            var manifest = File.ReadAllText(descriptor);
            File.WriteAllText(descriptor,manifest.Replace("ate.harmonics","ate.invalid"));
            Reject(() => RunPackage.Open(path));
            File.WriteAllText(descriptor,manifest);
            File.WriteAllBytes(module,[..bytes,0]);
            Reject(() => RunPackage.Open(path));
            File.Delete(module);
            Check(VisualProject.Read(source).Digest() == project.Digest(),"source readable without module");
            Reject(() => RunPackage.Publish(root,project));
            Reject(() => RunPackage.Open(path));
            var stations = "ABCD".Select(c => new StationInput(c.ToString(),"EXT-"+c)).ToArray();
            string failed = Path.Combine(root,"failed");
            Reject(() => package.RunAsync(failed,stations,default).GetAwaiter().GetResult());
            Check(!Directory.Exists(failed),"missing dependency before reservation");
            var passive = new VisualProject("OnlyLimit",[]).Reference(library);
            passive = passive with { Blocks=[analysis with { Disabled=true },
                ComponentAuthor.Instance(passive,library.Id,"limit","only",bindings:[new("input",Value:TestValue.Numeric(6,"%"))])] };
            var ordinary = RunPackage.Open(RunPackage.Publish(root,passive));
            Check(ordinary.RunAsync(root,stations,default).Result.Results.All(r => r.Verdict == TestVerdict.Fail)
                && loads == 0,"unused managed dependency did not block declarative node");
            File.WriteAllBytes(module,bytes);
            var algorithm = library.Nodes[0];
            void Wrong(ManagedCall call)
            {
                var invalid = library with { Nodes=[algorithm with { Managed=call },library.Nodes[1]] };
                Reject(() => RunPackage.Publish(root,HarmonicLibrary.Example(invalid)));
            }
            Wrong(algorithm.Managed! with { Module=pin with { Version=2 } });
            Wrong(algorithm.Managed! with { Version=2 });
            Wrong(algorithm.Managed! with { Algorithm="absent" });
            var wrongPort = library with { Nodes=[algorithm with { Outputs=[algorithm.Outputs[0],
                algorithm.Outputs[1] with { From="other" }] },library.Nodes[1]] };
            Reject(() => RunPackage.Publish(root,HarmonicLibrary.Example(wrongPort)));
            var events = new System.Collections.Concurrent.ConcurrentQueue<NodeEvent>();
            var batch = package.RunAsync(root,stations,default,reading:events.Enqueue).GetAwaiter().GetResult();
            Check(loads == 1,"one loaded image per batch, got "+loads+" "+string.Join(" ",batch.Results.SelectMany(r => r.Errors)));
            File.Delete(descriptor);
            File.Delete(module);
            Reject(() => RunPackage.Open(path));
            Check(batch.Results.Count == 4,"four stations");
            var ids = new HashSet<Guid>();
            var sources = new HashSet<Guid>();
            foreach (var r in batch.Results)
            {
                var key = new RunKey(batch.Id,r.StationRunId);
                var record = new RunArchive(root).ReadAsync(key).Result;
                Check(record.IntegrityVerified && record.ReportVerified && r.State == TestRunState.Completed && r.Verdict == TestVerdict.Pass,
                    $"module run {r.State} {r.Verdict} " + string.Join(" ",r.Errors) + " " + string.Join(" ",r.Steps.SelectMany(s => s.Diagnostics)));
                var steps = record.Run.Steps.Where(s => s.Outputs.ContainsKey("extension")).ToArray();
                Check(steps.Length == 2 && steps.All(s => ids.Add(s.Invocation.InvocationId) &&
                    s.Outputs["extension"].Text == "ate.harmonics@1 / spectrum@1" && s.Outputs["extensionHash"].Text == pin.Digest &&
                    s.Diagnostics.Any(d => d.Contains("4000")) && Guid.TryParse(s.Inputs["input"].Text,out var trace) &&
                    sources.Add(trace) && record.Traces.Any(t => t.Source == trace && t.Run == r.StationRunId)),
                    "per-call algorithm, version, raw trace, diagnostic and identity " + string.Join(" ",steps.SelectMany(s => s.Diagnostics)));
                var live = new VisualOutputs(project,r.DutId);
                foreach (var e in events.Where(e => e.Station == r.StationId)) live.Observe(e);
                foreach (var frame in new[] { VisualOutputs.Frame([live]),VisualOutputs.History(record) })
                {
                    foreach (var (id,n,amplitude) in new[] { ("analysis",8,2),("second",5,3) })
                    {
                        var s = frame.Snapshots.Single(x => x.Identity.Instance == id && x.Identity.Output == "spectrum");
                        Check(s.Root.Type.Identity == "ate.harmonics.spectrum@1" && s.Root.Value!.Items.Count == n &&
                            s.Identity.Run == r.StationRunId && Math.Abs(s.Root.Row("H1").Field("rms").Value!.Number-amplitude/Math.Sqrt(2)) < 1e-11,
                            "readable custom type and invocation");
                    }
                }
                if (r.StationId == "A")
                {
                    OutputCanvas canvas = null!;
                    using var ui = TestSession.Start("谐波",() => canvas = new(project.Display!.Pages.Single(),OutputCatalog.For(project)),
                        1080,680,backend:BackendKind.Offscreen,initialize:app => app.Theme=Ate.Runner.RunnerTheme.Value);
                    using var lifetime = canvas;
                    canvas.Show(VisualOutputs.History(record),"A");
                    Loaded(ui,() => !canvas.Loading);
                    Check(canvas.View("audio_bins").Keys.SequenceEqual(Enumerable.Range(1,8).Select(i => "H"+i)) &&
                        canvas.View("original").Plot.Last == 240 && canvas.View("original").Tag.Text == "0.0000 V" &&
                        OutputText.Number(-0.004,3) == "-0.004","offline custom type table with source");
                    if (args.Contains("--capture")) OutputPicture(ui,"harmonics");
                }
                var report = HistoryReport.Build(ReportTemplate.Default,key,record);
                Check(report.Pages.SelectMany(p => p).Count() == 16,"reconstruct all measurements without extension");
            }
            Check(loads == 1 && ids.Count == 8,"history never loaded code");
            ExtensionStore.Stage(new HarmonicAnalysis(),store);
            using var stop = new CancellationTokenSource();
            var longRun = project with { Blocks=[project.Blocks[0] with { Sampling=new(1_000_000,.25,50) },
                analysis with { Component=analysis.Component with { Inputs=[new("input","waveform"),
                    new("orders",Value:TestValue.Numeric(32,"count"))] } },project.Blocks[2]] };
            var cancelled = VisualRun.Execute(root,longRun,[stations[0]],stop.Token,reading:e =>
            {
                if (e.Before && e.Block.Id == analysis.Id) stop.CancelAfter(25);
            }).GetAwaiter().GetResult().Results.Single();
            Check(stop.IsCancellationRequested && cancelled.State == TestRunState.Cancelled &&
                cancelled.Steps.All(s => !s.Outputs.ContainsKey("out_spectrum")),"cancel before a partial result escapes");
            Console.WriteLine("Managed harmonics: known 5% THD, converter, cancellation, 8 isolated calls, missing/changed versions, ordinary nodes and extension-free replay passed");
        }
        finally
        {
            AppDomain.CurrentDomain.AssemblyLoad -= LoadedModule;
            AppContext.SetData("Ate.ExtensionRoot",prior);
        }
    }
}
