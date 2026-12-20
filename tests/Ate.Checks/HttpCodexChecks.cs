using System.Diagnostics;
using System.Text.Json;
using Ate;
using Ate.Collaboration;

internal static partial class VisualChecks
{
    // Optional client interoperability check. Discover just our synthetic fixture.
    // No saved account, thread, turn, prompt or model is needed.
    internal static async Task HttpCodex(string root,string adapter,string cli)
    {
        await HttpCodex(root,adapter,cli,development:false);
        await HttpCodex(root,adapter,cli,development:true);
    }
    private static async Task HttpCodex(string root,string adapter,string cli,bool development)
    {
        using var session=new StudioShare(root,()=>{},workflow:ExampleWorkflow(root),propose:true,allowRequirements:true);
        var (url,token)=await StartClientHttp(session,adapter,development);
        string home=Directory.CreateDirectory(Path.Combine(root,development?"development":"client")).FullName;
        await File.WriteAllTextAsync(Path.Combine(home,"config.toml"),McpConnection.ClientConfig(url,development));
        var info=new ProcessStartInfo(Path.GetFullPath(cli))
        {
            WorkingDirectory=home,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            ArgumentList={"app-server","--stdio","--strict-config"}
        };
        info.Environment.Clear();
        foreach (var key in new[] {"SystemRoot","TEMP","TMP","Path","PATHEXT","COMSPEC"})
            if (Environment.GetEnvironmentVariable(key) is string value) info.Environment[key]=value;
        foreach (var key in new[] {"CODEX_HOME","HOME","USERPROFILE","LOCALAPPDATA","APPDATA"})
            info.Environment[key]=home;
        if (token!=null) info.Environment["ATE_STUDIO_MCP_TOKEN"]=token;
        using var app=Process.Start(info)!;
        var errors=app.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var input=app.StandardInput;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        async Task<JsonElement> Rpc(int id,string method,object args)
        {
            await input.WriteLineAsync(JsonSerializer.Serialize(new {id,method,@params=args}));
            while (await app.StandardOutput.ReadLineAsync(timeout.Token) is string line)
            {
                using var data=JsonDocument.Parse(line);
                var reply=data.RootElement;
                if (!reply.TryGetProperty("id",out var target) || !target.TryGetInt32(out int number) || number!=id) continue;
                if (!reply.TryGetProperty("result",out var value))
                    throw new InvalidOperationException("Client RPC failed: "+method);
                return value.Clone();
            }
            throw new EndOfStreamException("Client exited before "+method);
        }
        try
        {
            await Rpc(1,"initialize",new {clientInfo=new {name="ate_checks",title="ATE Checks",version="1.0.0"}});
            await input.WriteLineAsync(JsonSerializer.Serialize(new {method="initialized",@params=new {}}));
            var status=Rpc(2,"mcpServerStatus/list",new {serverName="ate_studio",detail="toolsAndAuthOnly"});
            await AwaitHttp(()=>session.Connected || status.IsCompleted,"Codex discovery");
            if (!development && session.Connected) session.Approve();
            var data=(await status).GetProperty("data");
            var entry=data.EnumerateArray().Single(x=>x.GetProperty("name").GetString()=="ate_studio");
            var tools=entry.GetProperty("tools");
            Check(session.Approved && tools.EnumerateObject().Count()==17 &&
                tools.TryGetProperty("ate_workflow_guide",out _) && tools.TryGetProperty("ate_project_generate",out _),
                "Codex discovered 17 Studio tools");
            Console.WriteLine($"Codex CLI discovered 17 scoped tools using the copied TOML ({(development?"development":"protected")}, no model calls)");
        }
        finally
        {
            input.Close();
            if (!app.WaitForExit(4000)) app.Kill(entireProcessTree:true);
            await app.WaitForExitAsync();
            await errors.WaitAsync(TimeSpan.FromSeconds(5));
            session.Dispose();
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
