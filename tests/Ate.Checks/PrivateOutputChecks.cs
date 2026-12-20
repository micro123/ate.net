using Ate;
using Ate.Components;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

// The test assembly doubles as an explicitly staged module. Values here are synthetic.
public sealed class PrivateOutputProbe : IAteExtension, ITestStep
{
    internal static readonly OutputType Result = new("test", "mixed", 1, OutputKind.Record)
    {
        Fields = [
            new("ready", "就绪", OutputType.Basic(OutputKind.Boolean)),
            new("debug", "内部状态", OutputType.Basic(OutputKind.Boolean), Public:false),
            new("rows", "明细", new("test", "sample", 1, OutputKind.Table)
            {
                RowKey = "id", Fields = [
                    new("id", "记录号", OutputType.Basic(OutputKind.Identifier)),
                    new("value", "读数", OutputType.Basic(OutputKind.Number, "V")),
                    new("trim", "修正量", OutputType.Basic(OutputKind.Number, "V"), Sensitive:true),
                    new("internalSignal", "内部信号", OutputType.Channel("V"), Public:false)
                ]
            })
        ]
    };

    internal static ComponentLibrary Library(LibraryPin pin)
    {
        var node = new ComponentDefinition("sample", "模拟采样", [], [new("result", "采样", Result, "result")], [])
        {
            Managed = new(pin, "sample", 1), Report = [new("result", "采样电压", "rows.value")]
        };
        return new("demo.restricted", 1, "读数", [node]);
    }

    public ExtensionDeclaration Declaration => new("test.redaction", 1, [new("sample", 1, [], [new("result", Result)])]);
    public TestStepRegistration Register(ExtensionAlgorithm algorithm, IExtensionInputs inputs) => algorithm.Register(() => this);
    public IExtensionType Converter(string typeIdentity) => throw new InvalidDataException(typeIdentity);

    public Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
    {
        var row = TestValue.Record(new Dictionary<string, TestValue>
        {
            ["id"] = TestValue.String(context.Invocation.StationId),
            ["value"] = TestValue.Numeric(2.5, "V"),
            ["trim"] = TestValue.Numeric(604912.125, "V"),
            ["internalSignal"] = TestValue.String("SIM-HIDDEN-CHANNEL")
        });
        var value = TestValue.Record(new Dictionary<string, TestValue>
        {
            ["ready"] = TestValue.Bool(true), ["debug"] = TestValue.Bool(false), ["rows"] = TestValue.List([row])
        });
        return Task.FromResult(new TestStepOutput(new Dictionary<string, TestValue> { ["result"] = value }, TestVerdict.Pass));
    }
}

internal static partial class VisualChecks
{
    internal static void PrivateOutputs(string root)
    {
        string store = Path.Combine(root, "restricted-module");
        var prior = AppContext.GetData("Ate.ExtensionRoot");
        AppContext.SetData("Ate.ExtensionRoot", store);
        try
        {
            var pin = ExtensionStore.Stage(new PrivateOutputProbe(), store);
            var lib = PrivateOutputProbe.Library(pin);
            var node = lib.Nodes.Single();
            Reject(() => (lib with { Nodes = [node with { Report = [new("result", "私有字段", "rows.trim")] }] }).Validate());
            var typed = new VisualProject("PublicReadings", []).Reference(lib);
            var step = ComponentAuthor.Instance(typed, lib.Id, node.Key, "sample");
            var project = typed with { Blocks = [step] };
            var package = RunPackage.Open(RunPackage.Publish(root, project));
            var events = new System.Collections.Concurrent.ConcurrentQueue<NodeEvent>();
            var stations = "ABCD".Select(c => new StationInput(c.ToString(), "SIM-" + c)).ToArray();
            var batch = package.RunAsync(root, stations, default, reading: events.Enqueue).GetAwaiter().GetResult();
            File.Delete(Path.Combine(store, pin.Digest + ".dll"));
            File.Delete(Path.Combine(store, pin.Digest + ".ateext"));
            Check(batch.DataFile?.Saved == true, "private portable projection " + batch.DataFile?.Message);
            using var offline = new Ate.DataFiles.PortableData(batch.DataFile!.File!);
            foreach (var station in offline.Stations)
            {
                var cells = offline.Values(station,0);
                Check(cells.Any(c => c.Value == "2.5") && cells.All(c => !c.Path.Contains("trim") &&
                    !c.Path.Contains("debug") && c.Value != "SIM-HIDDEN-CHANNEL"),"portable visible subset");
            }
            foreach (var run in batch.Results)
            {
                var record = new RunArchive(root).ReadAsync(new(batch.Id, run.StationRunId)).GetAwaiter().GetResult();
                Check(record.IntegrityVerified && record.ReportVerified, "private output execution " + string.Join(" ", run.Errors));
                var stored = record.Run.Steps.Single().Outputs["out_result"];
                Check(stored.Fields["debug"].Kind == TestValueKind.Text &&
                    stored.Fields["rows"].Items[0].Fields["trim"].Kind == TestValueKind.Text, "typed fields redacted at persistence");
                Reject(() => PrivateOutputProbe.Result.Project(stored));
                var live = new VisualOutputs(project, run.DutId);
                foreach (var item in events.Where(e => e.Station == run.StationId)) live.Observe(item);
                var frames = new[] { VisualOutputs.Frame([live]), VisualOutputs.History(record) };
                foreach (var frame in frames)
                {
                    var snap = frame.Snapshots.Single(s => s.Identity.Instance == "sample");
                    var row = snap.Root.Field("rows").Row(run.StationId);
                    Check(snap.Root.Type.Fields!.Length == 2 && row.Type.Fields!.Length == 2 &&
                        snap.Root.Field("ready").Value!.Boolean && row.Field("value").Value!.Number == 2.5 &&
                        !row.Value!.Fields.ContainsKey("trim"), "visible subset on live and archived output");
                    Reject(() => snap.Root.Field("debug"));
                    Reject(() => snap.ReadSeries("SIM-HIDDEN-CHANNEL", default));
                }
                foreach (var file in Directory.GetFiles(Path.Combine(batch.Directory, "reports", run.StationId)))
                {
                    string text = File.ReadAllText(file);
                    Check(!text.Contains("604912.125") && !text.Contains("SIM-HIDDEN-CHANNEL"), "private output in " + Path.GetFileName(file));
                }
                var report = HistoryReport.Build(ReportTemplate.Default, new(batch.Id, run.StationRunId), record);
                Check(report.Pages.SelectMany(p => p).Single().Raw == "2.5", "reported public field");
            }
            var port = OutputCatalog.For(project).Single(p => p.Instance == "sample");
            Check(port.Type.Fields!.Length == 2 && port.Type.Field("rows").Type.Fields!.Length == 2,
                "public metadata in designer");
            Console.WriteLine("Private boolean, numeric field and channel redacted. Four public readings verified live and without installed code.");
        }
        finally { AppContext.SetData("Ate.ExtensionRoot", prior); }
    }
}
