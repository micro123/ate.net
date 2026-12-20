using Ate;
using Ate.Collaboration;
using Ate.Workflows;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

internal static partial class VisualChecks
{
    internal static void HttpDesktop(string root,bool capture)
    {
        using var app=new PcsWorkspace(root);
        var desk=app.Desk;
        DevelopmentDesktop(app,capture);
        desk.ShowWorkflows();
        var page=new WorkflowPage(app,desk.Shell.Find<Border>("WorkflowArea"));
        page.Press(1,"直流电源");
        page.Press(1,"新建空白工作流");
        page.Press(1,"高级连接");
        page.Press(1,"允许登记来源");
        using var session=desk.Workflows!.Share!;
        Check(session.Http==null && !session.Connected,"HTTP disabled when selecting scope");
        var port=page.Fields<TextBox>(1).Single(t=>t.AccessibleName=="HTTP 端口");
        Check(port.Text=="7463" && page.Fields<Button>(1).Any(b=>b.Text=="复制 MCP 配置"),"initial transport choices");
        if (capture) app.Capture("mcp-options");
        port.Text="70000";
        page.Press(1,"启用本机 HTTP");
        Check(session.Http==null && page.Fields<TextBlock>(1).Any(t=>t.Text.Contains("65535")),"port validation");
        port.Text="0";
        page.Press(1,"启用本机 HTTP");
        var host=session.Http??throw new Exception("HTTP companion missing or failed to start");
        AwaitHttp(()=>host.Url!=null || session.Closed,"desktop companion").GetAwaiter().GetResult();
        app.Ui.WaitForIdle();
        Check(!session.Closed && host.CanCopy && !session.Connected,"HTTP ready, waiting for tool request "+host.Error);
        var address=page.Fields<TextBox>(1).Single(t=>t.AccessibleName=="HTTP MCP 地址");
        Check(address.Text==host.Url && address.IsReadOnly && !page.Fields<Button>(1).Any(b=>b.Text=="批准工作流连接"),
            "ready address before client");
        if (capture) app.Capture("mcp-http");
        page.Press(1,"复制地址");
        Check(app.Ui.Window.GetClipboardText()==host.Url,"offscreen clipboard address");
        page.Press(1,"复制 Codex");
        string settings=app.Ui.Window.GetClipboardText();
        Check(settings==McpConnection.ClientConfig(host.Url!) && settings.Contains("bearer_token_env_var"),"TOML clipboard");
        page.Press(1,"复制令牌");
        string token=app.Ui.Window.GetClipboardText();
        app.Ui.Window.SetClipboardText("");
        Check(!host.CanCopy && token.Length==64 && !settings.Contains(token) &&
            !page.Fields<TextBlock>(1).Any(t=>t.Text.Contains(token)) && !page.Fields<TextBox>(1).Any(t=>t.Text.Contains(token)),
            "one copy, no token in view or config");
        using var peer=new HttpPeer(host.Url!,token);
        var list=peer.List();
        AwaitHttp(()=>session.Connected,"UI received request").GetAwaiter().GetResult();
        app.Ui.WaitForIdle();
        if (capture) app.Capture("mcp-approve");
        foreach (int width in new[] {1024,800,1440})
        {
            app.Ui.Window.RequestResize(width,width==800?480:width==1024?600:900);
            app.Ui.WaitForIdle();
            foreach (var button in page.Fields<Button>(1))
                Check(button.WindowBounds.X>=0 && button.WindowBounds.Right<=width+1 && button.WindowBounds.Width>=110,
                    "HTTP actions at "+width+" / "+button.Text);
            if (capture && width==800) app.Capture("mcp-compact");
        }
        page.Press(1,"批准工作流连接");
        Check(list.GetAwaiter().GetResult().Length==17 && session.Approved,"UI releases first enumeration");
        var context=peer.Call("ate_context",new{}).GetAwaiter().GetResult();
        var state=peer.Call("ate_workflow_task",new{version=context.GetProperty("version")}).GetAwaiter().GetResult();
        Check(state.GetProperty("next").GetProperty("tool").GetString()=="ate_source_register","approved workflow via HTTP");
        page.Press(0,"停止工作流共享");
        session.Completion.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
        Check(session.Closed && desk.Workflows.Share==null,"listener stops with UI");
        page.Press(-1,"返回工程");
        Console.WriteLine("HTTP MCP Studio controls, protected config, approval, scoped tools and shutdown passed");
    }

    private static void DevelopmentDesktop(PcsWorkspace app,bool capture)
    {
        var desk=app.Desk;
        var project=desk.Project;
        var page=new WorkflowPage(app,desk.Shell.Find<Border>("WorkflowArea"));
        const string url="http://127.0.0.1:7463/mcp";
        StudioShare Ready()
        {
            var share=desk.Workflows?.Share ?? throw new Exception("missing workflow connection "+desk.Status);
            AwaitHttp(()=>share.Http?.Url!=null || share.Closed,"development startup").GetAwaiter().GetResult();
            app.Ui.WaitForIdle();
            Check(!share.Closed && share.Http is {Url:url,Development:true,CanCopy:false} && share.Expiry==null &&
                !share.Connected && !share.Approved,"fixed, waiting for first request "+share.Http?.Error);
            Check(page.Fields<TextBox>(1).Single().Text==url && !page.Fields<Button>(1).Any(b=>
                b.Text.Contains("令牌") || b.Text.Contains("批准") || b.Text.Contains("启用")),"URL only");
            return share;
        }
        void Closed(StudioShare share)
        {
            share.Completion.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
            Check(share.Closed && !share.Approved && desk.Workflows?.Share==null,"development listener revoked");
            VerifyClosed(StudioLink.DefaultHttpPort).GetAwaiter().GetResult();
        }
        Check(desk.Workflows==null,"no automatic startup");
        if (capture) app.Capture("mcp-toolbar");
        app.Button("WorkflowMcp");
        using var first=Ready();
        var store=first.Workflow!;
        Check(store.Current.Template.Id=="general" && store.Current is {Sources.Length:0,Requirements.Length:0,Flows.Length:0},
            "one click starts an empty general workflow");
        if (capture) app.Capture("mcp-development");
        page.Press(1,"复制地址");
        Check(app.Ui.Window.GetClipboardText()==url,"stable address");
        page.Press(1,"复制 Codex");
        string config=app.Ui.Window.GetClipboardText();
        Check(config.ReplaceLineEndings("\n")=="[mcp_servers.ate_studio]\nurl = \""+url+"\"","URL-only Codex config");
        using var peer=new HttpPeer(url);
        using var legacy=new HttpPeer(url,modern:false);
        legacy.Initialize().GetAwaiter().GetResult();
        var foreign=peer.Request("tools/list",new {});
        foreign.Headers.Add("Origin","https://example.test");
        peer.Send(foreign,403).GetAwaiter().GetResult();
        Check(!first.Connected,"protocol handshake and rejected origins are not tool requests");
        var tools=peer.List().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Check(first.Approved && tools.Length==17 && tools.Contains("ate_requirement_propose") &&
            !tools.Contains("ate_simulate") && legacy.List().GetAwaiter().GetResult().SequenceEqual(tools),
            "first tool list without bearer or approval on both protocol versions");
        app.Ui.WaitForIdle();
        Check(page.Fields<Button>(1).Any(b=>b.Text=="复制地址") && page.Fields<Button>(-1).Any(b=>b.Text=="MCP 已连接"),
            "connected client keeps connection details");
        if (capture) app.Capture("mcp-development-connected");
        foreach (var (width,height) in new[]{(800,480),(1024,600),(1440,900)})
        {
            app.Ui.Window.RequestResize(width,height);
            app.Ui.WaitForIdle();
            var field=page.Fields<TextBox>(1).Single();
            var stop=page.Fields<Button>(0).Single(b=>b.Text=="停止 MCP");
            Check(field.IsReadOnly && field.WindowBounds.Width>245 && field.WindowBounds.Right<=width &&
                stop.WindowBounds.Bottom<=height-26 && stop.WindowBounds.Height>=30,"fixed address and visible stop at "+width);
            if (capture && width==800) app.Capture("mcp-development-compact");
        }
        JsonElement Call(string name,object args) => peer.Call(name,args).GetAwaiter().GetResult();
        var info=Call("ate_context",new {});
        string version=info.GetProperty("version").GetString()!;
        Check(info.GetProperty("development").GetBoolean() && !info.TryGetProperty("expires",out _) &&
            Call("ate_workflow_task",new{version}).GetProperty("next").GetProperty("tool").GetString()=="ate_source_register",
            "no spurious deadline or preloaded draft");
        Call("ate_source_register",new{version,revision=1,operation="refs",items=JsonSerializer.SerializeToElement(ExampleSources(),WorkflowJson.Json)});
        Call("ate_requirement_propose",new{version,revision=2,operation="draft",items=JsonSerializer.SerializeToElement(new[]{RequirementA()},WorkflowJson.Json)});
        Check(store.Current.Requirements.Single().Status==ReviewStatus.Pending,"manual requirement review remains required");
        page.Press(1,"查看条款草稿");
        page.Press(2,"确认条款");
        Call("ate_flow_from_recipe",new{version,revision=4,operation="flow",items=new[]{new{id="F1",requirement="R1",recipe=1}}});
        Check(store.Current.Flows.Single().Status==ReviewStatus.Pending,"manual flow review remains required");
        page.Press(-1,"03");
        page.Press(2,"确认流程");
        var generate=Call("ate_project_generate",new{version,revision=6,operation="generate",layout="Combined"});
        Check(generate.GetProperty("state").GetString()=="LOCAL_REVIEW_REQUIRED" && store.Current.Generation==null,
            "preview still needs in-app review");
        page.Press(-1,"MCP 待审");
        page.Press(1,"接受并查看生成预览");
        Check(store.Current.Generation?.Accepted==true && ReferenceEquals(desk.Project,project),"preview without opening project");
        page.Press(-1,"MCP");
        page.Press(0,"停止 MCP");
        Closed(first);

        using (var occupied=new TcpListener(IPAddress.Loopback,StudioLink.DefaultHttpPort))
        {
            occupied.Start();
            page.Press(1,"启动本机 MCP");
            using var failed=desk.Workflows!.Share!;
            failed.Completion.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            app.Ui.WaitForIdle();
            Check(failed.Closed && failed.Http is {Url:null} && failed.Http.Error?.Contains("7463")==true &&
                page.Fields<TextBlock>(1).Any(t=>t.Text.Contains("端口占用")) &&
                !page.Fields<TextBox>(1).Any(),"a busy port has no fallback or copyable URL");
            if (capture) app.Capture("mcp-port-busy");
        }
        page.Press(1,"启动本机 MCP");
        using var retry=Ready();
        using var again=new HttpPeer(url);
        var reopened=again.Call("ate_context",new{}).GetAwaiter().GetResult();
        Check(retry.Approved && retry.Workflow==store && reopened.GetProperty("version").GetString()!=version &&
            again.Call("ate_workflow_read",new{version}).GetAwaiter().GetResult().GetProperty("code").GetString()=="STALE_BASE",
            "retry same workflow, same address, new context");
        page.Press(-1,"返回工程");
        Closed(retry);
        desk.ShowWorkflows();
        page.Press(1,"直流电源");
        page.Press(1,"新建并启动 MCP");
        using var custom=Ready();
        Check(custom.Workflow!.Current.Template.Id=="dc","one-click launch preserves the selected template");
        page.Press(-1,"新建与继续");
        page.Press(0,"产品检测方案");
        Closed(custom);
        page.Press(1,"启动本机 MCP");
        using var existing=Ready();
        Check(existing.Workflow!.Current.Id==custom.Workflow.Current.Id,"source screen shares current workflow");
        page.Press(-1,"返回工程");
        Closed(existing);
        Button Welcome(string name) => WorkflowPage.Tree(app.View("Board")).OfType<Button>().Single(b=>b.Name==name);
        app.Ui.Window.RequestResize(800,480);
        app.Ui.WaitForIdle();
        var start=Welcome("StartDocumentWorkflow");
        var resume=Welcome("ContinueWorkflow");
        Check(start.WindowBounds.Bottom<=app.View("Board").WindowBounds.Bottom && start.WindowBounds.Width>160 &&
            start.WindowBounds.Right<resume.WindowBounds.X && desk.Workflows==null,"visible blank editor actions");
        if (capture) app.Capture("mcp-start-compact");
        app.Click(resume);
        Check(desk.Workflows is {Store:null, Share:null},"recent workflows never start the listener");
        page.Press(-1,"返回工程");
        app.Click(Welcome("StartDocumentWorkflow"));
        using var blank=Ready();
        Check(blank.Workflow!.Current is {Template.Id:"general",Revision:1, Sources.Length:0} &&
            ReferenceEquals(desk.Project,project),"start from empty editor without opening a project");
        page.Press(-1,"返回工程");
        Closed(blank);
        app.Ui.Window.RequestResize(1440,900);
        app.Ui.WaitForIdle();
        Console.WriteLine("Studio one-click MCP, URL-only config, local reviews, fixed-port conflict, retry and shutdown passed");
    }
}
