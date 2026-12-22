using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ate;
using Ate.Collaboration;
using Ate.DataFiles;
using Ate.Visual;
using Ate.Workflows;

internal static partial class VisualChecks
{
    private interface IToolCaller : IDisposable
    {
        Task<JsonElement> Call(string name,object arguments);
    }

    // Send real wire messages without depending on the server's SDK or its serializers.
    private sealed class HttpPeer(string url,string? token=null,bool modern=true) : IToolCaller
    {
        private readonly HttpClient _client=new(new SocketsHttpHandler { UseProxy=false,AllowAutoRedirect=false })
            { Timeout=TimeSpan.FromSeconds(40) };
        private int _id;

        internal HttpRequestMessage Request(string method,object parameters,bool notification=false)
        {
            const string version="2026-07-28";
            var payload=JsonSerializer.SerializeToElement(parameters).EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value);
            var request=new HttpRequestMessage(HttpMethod.Post,url);
            if (token!=null) request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            if (modern)
            {
                payload["_meta"]=JsonSerializer.SerializeToElement(new Dictionary<string,object>
                {
                    ["io.modelcontextprotocol/protocolVersion"]=version,
                    ["io.modelcontextprotocol/clientInfo"]=new {name="ate-checks",version="1"},
                    ["io.modelcontextprotocol/clientCapabilities"]=new {}
                });
                request.Headers.Add("MCP-Protocol-Version",version);
                request.Headers.Add("Mcp-Method",method);
                if (method=="tools/call") request.Headers.Add("Mcp-Name",payload["name"].GetString());
            }
            else if (method!="initialize") request.Headers.Add("MCP-Protocol-Version","2025-11-25");
            var body=new Dictionary<string,object>{{"jsonrpc","2.0"},{"method",method},{"params",payload}};
            if (!notification) body["id"]=Interlocked.Increment(ref _id);
            request.Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json");
            return request;
        }

        internal async Task<string> Send(HttpRequestMessage request,int status=200,CancellationToken cancel=default,string scenario="")
        {
            using var owned=request;
            using var response=await _client.SendAsync(request,cancel);
            var text=await response.Content.ReadAsStringAsync(cancel);
            Check(!response.Headers.Contains("Mcp-Session-Id") && (token==null || !text.Contains(token)),"no HTTP session ID or credentials");
            Check((int)response.StatusCode==status,$"MCP HTTP {scenario} expected {status}, got {(int)response.StatusCode}: {text[..Math.Min(text.Length,220)]}");
            if (status!=200) return text;
            string? type=response.Content.Headers.ContentType?.MediaType;
            Check(type is "application/json" or "text/event-stream","response content type "+type);
            if (type=="text/event-stream")
                text=text.Split('\n').Last(s=>s.StartsWith("data:") && s.Contains("jsonrpc"))[5..].Trim();
            return text;
        }

        internal async Task<JsonElement> Result(string method,object parameters)
        {
            string text=await Send(Request(method,parameters));
            using var doc=JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("result",out var result))
                throw new InvalidOperationException("MCP "+method+" returned "+text[..Math.Min(240,text.Length)]);
            return result.Clone();
        }

        internal async Task Initialize()
        {
            var result=await Result("initialize",new {protocolVersion="2025-11-25",capabilities=new {},clientInfo=new {name="checks",version="1"}});
            Check(result.GetProperty("protocolVersion").GetString()=="2025-11-25","legacy HTTP protocol");
            Check((await Send(Request("notifications/initialized",new {},notification:true),202)).Length==0,"HTTP notification");
        }

        internal async Task<string[]> List() => (await Result("tools/list",new{})).GetProperty("tools").EnumerateArray()
            .Select(t=>t.GetProperty("name").GetString()!).ToArray();
        public async Task<JsonElement> Call(string name,object arguments) =>
            (await Result("tools/call",new {name,arguments})).GetProperty("structuredContent");
        public void Dispose() => _client.Dispose();
    }

    private static async Task AwaitHttp(Func<bool> test,string what)
    {
        long end=Environment.TickCount64+15000;
        while (!test() && Environment.TickCount64<end) await Task.Delay(20);
        Check(test(),"timeout: "+what);
    }

    private static async Task<(string Url,string Token)> StartHttp(StudioShare share,string adapter,int port=0)
    {
        share.StartHttp(port,adapter);
        var host=share.Http!;
        await AwaitHttp(()=>host.Url!=null || share.Closed,"listen");
        Check(!share.Closed && !share.Connected && !share.Approved && host.CanCopy,"HTTP startup: "+host.Error);
        string secret="";
        host.CopyOnce(s=>{secret=s; return true;});
        Check(!host.CanCopy && secret.Length==64 && !host.Url!.Contains(secret),"one-time delivery");
        return (host.Url!,secret);
    }

    private static async Task<(string Url,string? Token)> StartClientHttp(StudioShare share,string adapter,bool development)
    {
        if (!development) return await StartHttp(share,adapter);
        share.StartHttp(StudioLink.DefaultHttpPort,adapter,development:true);
        var host=share.Http!;
        await AwaitHttp(()=>host.Url!=null || share.Closed,"development listener");
        Check(!share.Closed && host.Url==StudioLink.DevelopmentUrl && share.Expiry==null && !host.CanCopy,
            "fixed local endpoint without token or deadline: "+host.Error);
        return (host.Url!,null);
    }

    private static async Task<string[]> ApproveHttp(StudioShare share,HttpPeer client)
    {
        var pending=client.List();
        await AwaitHttp(()=>share.Connected,"await approval");
        Check(!pending.IsCompleted && !share.Approved,"withhold HTTP tools until local approval");
        share.Approve();
        return await pending;
    }

    private static async Task HttpContract(HttpPeer peer,string url,StudioShare share)
    {
        HttpRequestMessage Call() => peer.Request("tools/call",new {name="ate_context",arguments=new {}});
        var noToken=Call();
        noToken.Headers.Authorization=null;
        await peer.Send(noToken,401);
        var wrong=Call();
        wrong.Headers.Authorization=new AuthenticationHeaderValue("Bearer",new string('0',64));
        await peer.Send(wrong,401);
        var foreign=Call();
        foreign.Headers.Add("Origin","https://example.test");
        await peer.Send(foreign,403);
        var disallowed=Call();
        disallowed.Headers.Host="example.test";
        await peer.Send(disallowed,403);
        var query=Call();
        query.RequestUri=new Uri(url+"?unused=1");
        await peer.Send(query,404);
        var get=Call();
        get.Method=HttpMethod.Get;
        await peer.Send(get,405);
        var big=Call();
        big.Content=new StringContent(new string(' ',530000),Encoding.UTF8,"application/json");
        await peer.Send(big,413);
        var badType=Call();
        badType.Content=new StringContent("{}");
        await peer.Send(badType,415);
        var unknown=peer.Request("unknown/method",new {});
        Check((await peer.Send(unknown,404)).Contains("-32601"),"unknown method");
        foreach (var (header,value) in new (string,string?)[]
        {
            ("Mcp-Method","tools/list"),("Mcp-Name","ate_read"),("Mcp-Name",null),("Mcp-Method",null),
            ("MCP-Protocol-Version",null),("MCP-Protocol-Version","2025-11-25")
        })
        {
            var mismatch=Call();
            mismatch.Headers.Remove(header);
            if (value!=null) mismatch.Headers.Add(header,value);
            var error=await peer.Send(mismatch,400,scenario:header+"="+value);
            Check(error.Contains("-32020"),"expected HeaderMismatch for "+header+" "+value+" got "+error[..Math.Min(error.Length,160)]);
        }
        var noMeta=Call();
        noMeta.Content=new StringContent(JsonSerializer.Serialize(new {jsonrpc="2.0",id=30,method="tools/call",
            @params=new {name="ate_context",arguments=new {}}}),Encoding.UTF8,"application/json");
        var missing=await peer.Send(noMeta,400,scenario:"modern missing metadata");
        Check(missing.Contains("-32602") && missing.Contains("protocolVersion"),"missing protocol metadata is invalid params");
        var future=peer.Request("server/discover",new {});
        var futureBody=(await future.Content!.ReadAsStringAsync()).Replace("2026-07-28","2099-01-01");
        future.Content=new StringContent(futureBody,Encoding.UTF8,"application/json");
        future.Headers.Remove("MCP-Protocol-Version");
        future.Headers.Add("MCP-Protocol-Version","2099-01-01");
        var unsupported=await peer.Send(future,400,scenario:"unsupported version");
        Check(unsupported.Contains("-32022") && unsupported.Contains("2026-07-28"),"advertise supported versions");
        Check(!share.Connected && !share.Approved,"HTTP errors never prompt for approval");
        var encoded=Call();
        encoded.Headers.Remove("Mcp-Name");
        encoded.Headers.Add("Mcp-Name","=?base64?"+Convert.ToBase64String("ate_context"u8)+"?=");
        encoded.Headers.Add("Origin",new Uri(url).GetLeftPart(UriPartial.Authority));
        Check((await peer.Send(encoded)).Contains("OUT_OF_SCOPE"),"no context before approval");
    }

    internal static async Task StudioMcpHttp(string root,string adapter)
    {
        var store=ExampleWorkflow(root);
        using var session=new StudioShare(root,()=>{},workflow:store,propose:true,allowRequirements:true);
        var (url,token)=await StartHttp(session,adapter);
        using var peer=new HttpPeer(url,token);
        using var legacy=new HttpPeer(url,token,modern:false);
        session.Approve();
        Check(!session.Approved,"launch is not a client connection");
        await peer.Result("server/discover",new {});
        await legacy.Initialize();
        Check(!session.Connected,"protocol handshake alone cannot request approval");
        await HttpContract(peer,url,session);
        var tools=await ApproveHttp(session,peer);
        var oldTools=await legacy.List();
        Check(tools.Length==17 && tools.SequenceEqual(oldTools),"same authorized tools on both revisions");
        string version=(await peer.Call("ate_context",new {})).GetProperty("version").GetString()!;
        Check((await legacy.Call("ate_context",new {})).GetProperty("version").GetString()==version,"same frozen grant");
        Check((await peer.Call("ate_simulate",new {version})).GetProperty("code").GetString()=="OUT_OF_SCOPE","scope on call");
        const string propose="ate_source_register";
        var add=new {version,revision=1,operation="add",items=new[] {new {id="D3",title="提交流程练习"}}};
        var concurrent=await Task.WhenAll(Enumerable.Range(0,6).Select(i=>(i%2==0?peer:legacy).Call(propose,add)));
        Check(concurrent.All(x=>x.GetProperty("state").GetString()=="SOURCES_REGISTERED") && store.Current.Revision==2 &&
            store.Current.Sources.Length==3,"concurrent retries applied once");
        using (var fresh=new HttpPeer(url,token))
        {
            var result=await fresh.Call(propose,add);
            Check(result.GetProperty("state").GetString()=="SOURCES_REGISTERED" && store.Current.Revision==2,"idempotent reconnect");
            Check((await fresh.Call(propose,add with {revision=2})).GetProperty("code").GetString()=="OPERATION_CONFLICT",
                "reconnect retains operation identity");
        }
        int port=new Uri(url).Port;
        using (var conflict=new StudioShare(root,()=>{},VisualExamples.LoadSweep()))
        {
            conflict.StartHttp(port,adapter);
            await conflict.Completion.WaitAsync(TimeSpan.FromSeconds(8));
            Check(conflict.Closed && conflict.Http!.Url==null && conflict.Http.Error!=null && session.Approved,
                "occupied port leaves original listener alone");
        }
        Check((await peer.List()).Length==17,"original grant remains live");
        session.Dispose();
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        Check(!session.Approved,"revoked");
        await VerifyClosed(port);
        using (var replacement=new StudioShare(root,()=>{},workflow:store))
        {
            var next=await StartHttp(replacement,adapter,port);
            Check(url==next.Url && token!=next.Token,"fixed URL with new credential");
            using var stale=new HttpPeer(url,token);
            await stale.Send(stale.Request("tools/list",new{}),401);
            Check(!replacement.Connected,"old key is invalid");
            using var restricted=new HttpPeer(url,next.Token);
            using (var abort=new CancellationTokenSource())
            {
                var delayed=restricted.Send(restricted.Request("tools/list",new{}),cancel:abort.Token);
                await AwaitHttp(()=>replacement.Connected,"pending HTTP tools/list");
                abort.Cancel();
                try { await delayed; throw new Exception("uncancelled list"); }
                catch (OperationCanceledException) { }
            }
            var read=await ApproveHttp(replacement,restricted);
            Check(read.Length==10 && !read.Contains(propose),"read-only grant after cancellation");
            Check((await restricted.Call(propose,add)).GetProperty("code").GetString()=="OUT_OF_SCOPE" &&
                (await restricted.Call("ate_workflow_read",new {version})).GetProperty("code").GetString()=="STALE_BASE",
                "stale list and version cannot cross grants");
            replacement.Dispose();
            await replacement.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        }
        Check(!File.ReadAllText(Path.Combine(root,"collaboration","audit.jsonl")).Contains(token),"no credentials in audit");
        await HttpLifetime(adapter,closeInput:true);
        await HttpLifetime(adapter,closeInput:false);
        await HttpScopes(root,adapter);
        await ResourceCollaboration(root,adapter,true);
        Console.WriteLine("MCP Streamable HTTP checks passed (versions, consent, metadata, reconnect, revocation, expiry, parent exit)");
    }

    private static async Task HttpScopes(string root,string adapter)
    {
        var project=VisualExamples.LoadSweep();
        using (var share=new StudioShare(root,()=>{},project,propose:true,simulate:true))
        {
            var (url,token)=await StartHttp(share,adapter);
            using var original=new HttpPeer(url,token);
            var tools=await ApproveHttp(share,original);
            Check(tools.Contains("ate_test_propose") && !tools.Contains("ate_workflow_task"),"project grant only");
            var version=(await original.Call("ate_context",new {})).GetProperty("version").GetString();
            var proposal=new {version,operation="limit",node="test",low=4.9,high=5.05};
            var change=await original.Call("ate_test_propose",proposal);
            Check(change.GetProperty("state").GetString()=="LOCAL_REVIEW_REQUIRED" &&
                share.Pending=="limit" && project.Blocks[4].Low==4.95,"HTTP cannot apply a change");
            share.Decide("limit",false,_=>throw new Exception("unexpected application"));
            var run=new {version,operation="trial",station="D"};
            await original.Call("ate_simulate",run);
            Check(share.JobState=="LOCAL_REVIEW_REQUIRED","HTTP cannot start simulation");
            share.DecideJob("trial",true);
            original.Dispose();
            await share.Worker.WaitAsync(TimeSpan.FromSeconds(45));
            using var reconnect=new HttpPeer(url,token);
            var job=await reconnect.Call("ate_job",new {operation="trial"});
            Check(job.GetProperty("state").GetString()=="FAIL" && (await reconnect.Call("ate_simulate",run))
                .GetProperty("state").GetString()=="FAIL","job and retry survive HTTP disconnect");
            share.Dispose();
            await share.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        }
        var meter=Ate.Simulation.DriverDraft.New(Ate.Simulation.SimulationRuntime.Meter);
        var draft=meter with {Source="module.exports = { measureVoltage(){return {voltage:0};} };"};
        using (var driver=new StudioShare(root,()=>{},driver:new DriverEdit(draft,"measureCurrent")))
        {
            var (url,token)=await StartHttp(driver,adapter);
            using var client=new HttpPeer(url,token);
            Check((await ApproveHttp(driver,client)).Contains("ate_driver_probe"),"driver tools");
            var version=(await client.Call("ate_context",new {})).GetProperty("version").GetString();
            var method=await client.Call("ate_read",new{version});
            Check(method.GetProperty("expected").GetString()=="absent" && !method.GetRawText().Contains("measureVoltage"),
                "driver grant excludes other methods");
            driver.Dispose();
            await driver.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        }
        var package=RunPackage.Open(RunPackage.Publish(root,project));
        var batch=await package.RunAsync(root,"ABCD".Select(id=>new StationInput(id.ToString(),"HTTP-"+id)).ToArray(),default);
        using var data=new PortableData(batch.DataFile!.File!);
        var station=data.Stations.Single(d=>d.Summary.Station=="D");
        var analysis=new DataAnalysis(data,station,station.Series.Single(s=>s.Key=="item/test"));
        foreach (bool plot in new[] {false,true})
        {
            using var view=new StudioShare(root,()=>{},data:analysis,from:1,to:2,imageOnly:plot);
            var (url,token)=await StartHttp(view,adapter);
            using var reader=new HttpPeer(url,token);
            var tools=await ApproveHttp(view,reader);
            Check(!tools.Contains("ate_evidence") && tools.Contains("ate_data_plot")==plot,"no raw data");
            var version=(await reader.Call("ate_context",new {})).GetProperty("version").GetString();
            if (plot)
            {
                var ticket=await reader.Call("ate_data_analyze",new {version});
                var args=new {version,analysisId=ticket.GetProperty("analysisId").GetString()};
                var picture=await reader.Result("tools/call",new {name="ate_data_plot",arguments=args});
                var image=picture.GetProperty("content")[0];
                Check(image.GetProperty("mimeType").GetString()=="image/png" &&
                    image.GetProperty("data").GetBytesFromBase64().Length>100 && !picture.TryGetProperty("structuredContent",out _),
                    "HTTP image-only grant");
            }
            else
            {
                var stats=await reader.Call("ate_data_analyze",new {version,from=1,to=2});
                Check(Math.Abs(stats.GetProperty("stats").GetProperty("Mean").GetDouble()-4.965)<1e-9,"HTTP fixed statistics");
                var denied=await reader.Call("ate_data_analyze",new {version,from=1,to=1});
                Check(denied.GetProperty("code").GetString()=="OUT_OF_SCOPE","cannot narrow statistics");
            }
            view.Dispose();
            await view.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        }
    }

    private static async Task VerifyClosed(int port)
    {
        using var probe=new TcpClient();
        try
        {
            await probe.ConnectAsync(IPAddress.Loopback,port).WaitAsync(TimeSpan.FromSeconds(3));
            throw new Exception("HTTP port remained open");
        }
        catch (SocketException e) when (e.SocketErrorCode==SocketError.ConnectionRefused) { }
    }

    private static async Task HttpLifetime(string adapter,bool closeInput)
    {
        // Emulate Studio with a short-lived private bootstrap. No business tool request
        // is sent, so cleanup cannot depend on the next round trip to Studio.
        var instance=Guid.NewGuid();
        using var pipe=new NamedPipeServerStream(StudioLink.PipeName(instance),PipeDirection.InOut,1,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var child=Process.Start(new ProcessStartInfo(Path.GetFullPath(adapter))
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true})!;
        try
        {
            var expires=DateTimeOffset.UtcNow.AddSeconds(closeInput?60:3);
            var frame=new HttpBootstrap(instance,Guid.NewGuid(),0,RandomNumberGenerator.GetBytes(32),expires);
            await StudioLink.Send(child.StandardInput.BaseStream,frame,deadline.Token);
            await pipe.WaitForConnectionAsync(deadline.Token);
            var ack=await StudioLink.Receive<HttpReady>(pipe,deadline.Token);
            Check(ack.Proof==frame.Proof && ack.Port>0,"private HTTP bootstrap");
            if (closeInput) child.StandardInput.Close();
            await child.WaitForExitAsync(deadline.Token);
            Check(child.ExitCode==0 && (closeInput || DateTimeOffset.UtcNow>=expires.AddMilliseconds(-100)),
                "idle listener exit on "+(closeInput?"parent close":"time limit"));
            await VerifyClosed(ack.Port);
        }
        finally
        {
            if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
        }
    }

    internal static async Task HttpPython(string root,string adapter)
    {
        await HttpPython(root,adapter,development:false);
        await HttpPython(root,adapter,development:true);
    }

    private static async Task HttpPython(string root,string adapter,bool development)
    {
        using var session=new StudioShare(root,()=>{},workflow:ExampleWorkflow(root),propose:true,allowRequirements:true);
        var (url,token)=await StartClientHttp(session,adapter,development);
        var info=new ProcessStartInfo("python3")
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            ArgumentList={"-B","-P","tools/validation/check-studio-mcp-http.py","--port",new Uri(url).Port.ToString(),
                development?"--development":"--token-stdin"}
        };
        using var process=Process.Start(info)!;
        try
        {
            if (token!=null) await process.StandardInput.WriteLineAsync(token);
            process.StandardInput.Close();
            await AwaitHttp(()=>session.Connected || process.HasExited,"Python MCP");
            Check(session.Connected,"Python client reached tools/list");
            if (!development) session.Approve();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            string summary=await process.StandardOutput.ReadToEndAsync();
            Check(process.ExitCode==0 && summary.Contains("17 tools") && session.Approved,"independent Python MCP SDK");
            Console.WriteLine($"Python MCP SDK ({(development?"development":"protected")}) "+summary.TrimEnd().Split('\n')[^1]);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            session.Dispose();
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
