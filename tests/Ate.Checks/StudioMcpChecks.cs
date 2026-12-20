using System.Diagnostics;
using System.Text.Json;
using Ate;
using Ate.Collaboration;
using Ate.DataFiles;
using Ate.Visual;

internal static partial class VisualChecks
{
    internal static async Task StudioMcp(string root, string adapter)
    {
        FlowReview(root,adapter);
        await FlowCollaboration(root,adapter);
        var project = VisualExamples.LoadSweep();
        using var session = new StudioShare(root,() => {},project,propose:true,simulate:true);
        using var client = new Adapter(adapter,session);
        await client.Initialize();
        Check((await client.List()).Length == 0 && session.Connected, "pre-approval tool list");
        session.Approve();
        var tools = await client.List();
        Check(tools.Contains("ate_test_propose") && !tools.Contains("ate_evidence") && !tools.Contains("apply"), "per-session tools");
        string version = (await client.Call("ate_context",new {})).GetProperty("version").GetString()!;
        var nodes = (await client.Call("ate_read",new { version })).GetProperty("nodes");
        Check((await client.Call("ate_test_propose",new { version,operation="structure",reason="edit",
            actions=new[] { new { op="remove",node="test" } } })).GetProperty("code").GetString()=="INVALID_EDIT",
            "fixed limit grants cannot edit structure");
        Check(nodes.GetArrayLength() == 8, "frozen project");
        var change = new { version,operation="proposal",node="test",low=4.9,high=5.05 };
        const string propose = "ate_test_propose";
        string State(JsonElement result) => result.GetProperty("state").GetString()!;
        Check(State(await client.Call(propose,change)) == "LOCAL_REVIEW_REQUIRED" &&
            State(await client.Call(propose,change)) == "LOCAL_REVIEW_REQUIRED" && session.Description.Contains("放宽"),"review and retry");
        Check((await client.Call(propose,change with { low=4.8 })).GetProperty("code").GetString() == "OPERATION_CONFLICT","operation conflict");
        VisualProject? applied = null;
        session.Decide("proposal",true,p => applied=p);
        Check(applied!.Blocks[4].Low == 4.9 && project.Blocks[4].Low == 4.95, "local application only");
        var run = new { version, operation="run",station="D" };
        Check(State(await client.Call("ate_simulate",run)) == "LOCAL_REVIEW_REQUIRED","local permission");
        session.DecideJob("run",true);
        await session.Worker.WaitAsync(TimeSpan.FromSeconds(45));
        Check(session.JobState == "FAIL", "isolated D outcome " + session.JobState);
        for (int i=0;i<30;i++)
        {
            string operation = "sim"+i;
            await client.Call("ate_simulate",run with { operation=operation });
            for (int j=0;j<2;j++)
                Check(State(await client.Call("ate_cancel",new { operation })) == "CANCELLED","idempotent cancel");
        }
        session.Dispose();
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!session.Approved,"revocation");
        var pkg = RunPackage.Open(RunPackage.Publish(root,project));
        var batch = await pkg.RunAsync(root,"ABCD".Select(c => new StationInput(c.ToString(),"SHARED-"+c)).ToArray(),default);
        using var data = new PortableData(batch.DataFile!.File!);
        var d = data.Stations.Single(s => s.Summary.Station=="D");
        var analysis = new DataAnalysis(data,d,d.Series.Single(s => s.Key=="item/test"));
        using var share = new StudioShare(root,() => {},data:analysis,from:1,to:2);
        using var modern = new Adapter(adapter,share);
        await modern.Discover();
        share.Approve();
        Check(!(await modern.List()).Contains("ate_evidence"),"no raw points");
        version = (await modern.Call("ate_context",new {})).GetProperty("version").GetString()!;
        var stats = (await modern.Call("ate_data_analyze",new { version,from=1,to=2 })).GetProperty("stats");
        Check(Math.Abs(stats.GetProperty("Mean").GetDouble()-4.965)<1e-9,"same computation as Studio");
        Check((await modern.Call("ate_data_analyze",new { version,from=0,to=1 })).GetProperty("code").GetString()=="OUT_OF_SCOPE",
            "outside shared interval");
        Check((await modern.Call("ate_data_analyze",new { version,from=1,to=1 })).GetProperty("code").GetString()=="OUT_OF_SCOPE",
            "statistics-only grant must not expose individual points through narrower queries");
        using var graph = new StudioShare(root,() => {},data:analysis,from:1,to:2,imageOnly:true);
        using var plotting = new Adapter(adapter,graph);
        await plotting.Initialize();
        graph.Approve();
        version = (await plotting.Call("ate_context",new {})).GetProperty("version").GetString()!;
        var ticket = await plotting.Call("ate_data_analyze",new { version });
        Check(ticket.EnumerateObject().Count()==1,"image grant returns opaque handle only");
        await plotting.Plot(version,ticket.GetProperty("analysisId").GetString()!);
        var a = data.Stations.Single(s => s.Summary.Station=="A");
        var reference = new DataAnalysis(data,a,a.Series.Single(s => s.Key=="item/test"));
        Reject(() => { using var denied = new StudioShare(root,()=>{},data:analysis,from:1,to:2,baseline:reference); });
        using var sharedPair = new StudioShare(root,()=>{},data:analysis,from:1,to:2,baseline:reference,raw:true);
        using var paired = new Adapter(adapter,sharedPair);
        await paired.Initialize();
        sharedPair.Approve();
        version = (await paired.Call("ate_context",new {})).GetProperty("version").GetString()!;
        var pair = await paired.Call("ate_evidence",new { version,offset=0,count=2 });
        Check(Math.Abs(pair.GetProperty("points")[1].GetProperty("difference").GetDouble()+.075)<1e-9,"paired selections");
        using var eventShare = new StudioShare(root,()=>{},data:analysis,from:2,to:2,eventsOnly:true);
        using var logClient = new Adapter(adapter,eventShare);
        await logClient.Initialize();
        eventShare.Approve();
        version = (await logClient.Call("ate_context",new {})).GetProperty("version").GetString()!;
        Check(!(await logClient.List()).Contains("ate_data_analyze") &&
            (await logClient.Call("ate_evidence",new { version,offset=0,count=1 })).GetProperty("code").GetString()=="OUT_OF_SCOPE","events only");
        var visible = await logClient.Call("ate_evidence",new { version,kind="events",offset=0,count=100 });
        Check(visible.GetProperty("events").GetArrayLength()==data.Events(d).Count(e => e.Invocation==analysis.Call(1)!.Id) &&
            visible.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("verdict").GetString()=="Fail") &&
            !visible.GetRawText().Contains("SHARED-D"),"authorized call without identifiers");
        var meter = Ate.Simulation.DriverDraft.New(Ate.Simulation.SimulationRuntime.Meter);
        var missing = meter with { Source="module.exports = { measureVoltage(){return {voltage:scpi.queryNumber('MEAS:VOLT?')};} };" };
        using var driver = new StudioShare(root,() => {},driver:new DriverEdit(missing,"measureCurrent"));
        using var driverClient = new Adapter(adapter,driver);
        await driverClient.Initialize();
        driver.Approve();
        version = (await driverClient.Call("ate_context",new {})).GetProperty("version").GetString()!;
        var signature = await driverClient.Call("ate_read",new {version});
        Check(signature.GetProperty("source").ValueKind==JsonValueKind.Null &&
            signature.GetProperty("expected").GetString()=="absent" && !signature.GetRawText().Contains("measureVoltage"),
            "missing member grant reveals no existing source");
        var code = "measureCurrent() { return {current: scpi.queryNumber('MEAS:CURR?')}; }";
        var patch = new { version,operation="fix",method="measureCurrent",expected="absent",source=code };
        Check(State(await driverClient.Call("ate_driver_propose",patch))=="LOCAL_REVIEW_REQUIRED","new meter method");
        foreach (string fault in new[] { "none","late" })
        {
            var probe = new { version,operation=fault,method="measureCurrent",proposal="fix",fault,timeoutMs=fault=="late"?150:2000 };
            Check(State(await driverClient.Call("ate_driver_probe",probe))=="LOCAL_REVIEW_REQUIRED","probe permission");
            driver.DecideJob(fault,true);
            await driver.Worker.WaitAsync(TimeSpan.FromSeconds(40));
            Check(driver.JobState == (fault=="late"?"SIMULATED_FAULT":"PASS"), "driver " + fault + " " + driver.JobState);
        }
        var existing = meter with { Source="// unrelated module comment\n"+meter.Source, Method="measureCurrent" };
        using var replace = new StudioShare(root,()=>{},driver:new DriverEdit(existing,"measureCurrent",true));
        using var editor = new Adapter(adapter,replace);
        await editor.Initialize();
        replace.Approve();
        version = (await editor.Call("ate_context",new {})).GetProperty("version").GetString()!;
        var original = await editor.Call("ate_read",new {version});
        string anchor = original.GetProperty("expected").GetString()!;
        string member = original.GetProperty("source").GetString()!;
        Check(member.Contains("measureCurrent") && !original.GetRawText().Contains("measureVoltage") &&
            !original.GetRawText().Contains("unrelated module comment"),"selected method projection");
        var update = patch with { version=version,expected=anchor,operation="replace" };
        Check((await editor.Call("ate_driver_propose",update with {expected="absent"})).GetProperty("code").GetString()=="STALE_BASE",
            "replacement requires current member digest");
        Check((await editor.Call("ate_driver_propose",update with {source=code+", measureVoltage() {}"}))
            .GetProperty("code").GetString()=="INVALID_EDIT","no second export");
        Check(State(await editor.Call("ate_driver_propose",update))=="LOCAL_REVIEW_REQUIRED","review replacement");
        Ate.Simulation.DriverDraft? replaced = null;
        replace.DecideDriver("replace",true,draft => replaced=draft);
        Check(replaced==existing with {Source=existing.Source.Replace(member,code,StringComparison.Ordinal)},"only selected method changed");
        Console.WriteLine("Studio MCP stdio, local review, retries, isolated simulation, cancellation, versioned data sharing passed");
    }

    private sealed class Adapter : IToolCaller
    {
        private readonly Process _process;
        private int _id;
        private bool _modern;
        internal Adapter(string adapter,StudioShare share,bool waitForApproval=false)
        {
            bool managed=adapter.EndsWith(".dll",StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo(managed?"dotnet":Path.GetFullPath(adapter))
            {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true
            };
            if (managed) start.ArgumentList.Add(Path.GetFullPath(adapter));
            start.ArgumentList.Add("--instance");
            start.ArgumentList.Add(share.Instance.ToString("N"));
            if (waitForApproval) start.ArgumentList.Add("--wait-for-approval");
            _process = Process.Start(start)!;
        }
        private async Task<JsonElement> Send(string method,object parameters)
        {
            var payload=JsonSerializer.SerializeToElement(parameters).EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value);
            if (_modern) payload["_meta"]=JsonSerializer.SerializeToElement(new Dictionary<string,object>
            {
                ["io.modelcontextprotocol/protocolVersion"]="2026-07-28",
                ["io.modelcontextprotocol/clientInfo"]=new { name="checks",version="1" },
                ["io.modelcontextprotocol/clientCapabilities"]=new {}
            });
            await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc="2.0",id=++_id,method,@params=payload }));
            string? line=await _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(12));
            if (line == null) throw new Exception("stdio disconnected");
            using var doc=JsonDocument.Parse(line);
            if (!doc.RootElement.TryGetProperty("result",out var result)) throw new Exception(line);
            return result.Clone();
        }
        internal async Task Initialize()
        {
            var response=await Send("initialize",new { protocolVersion="2025-11-25",capabilities=new {},clientInfo=new { name="checks",version="1" } });
            Check(response.GetProperty("protocolVersion").GetString()=="2025-11-25","legacy protocol");
            await _process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        }
        internal async Task Discover()
        {
            _modern=true;
            await Send("server/discover",new {});
        }
        internal async Task Plot(string version,string analysisId)
        {
            var reply = await Send("tools/call",new { name="ate_data_plot",arguments=new { version,analysisId } });
            var image=reply.GetProperty("content")[0];
            Check(image.GetProperty("mimeType").GetString()=="image/png" &&
                image.GetProperty("data").GetBytesFromBase64().Length > 100 && !reply.TryGetProperty("structuredContent",out _),
                "image-only permission");
        }
        internal async Task<string[]> List() => (await Send("tools/list",new {})).GetProperty("tools").EnumerateArray()
            .Select(t=>t.GetProperty("name").GetString()!).ToArray();
        public async Task<JsonElement> Call(string name,object arguments) =>
            (await Send("tools/call",new { name,arguments })).GetProperty("structuredContent");
        public void Dispose()
        {
            _process.StandardInput.Close();
            if (!_process.WaitForExit(2000)) _process.Kill(true);
            _process.Dispose();
        }
    }
}
