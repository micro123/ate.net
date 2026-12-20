using System.Text.Json;
using Ate;
using Ate.Collaboration;
using Ate.Visual;
using Ate.Workflows;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using static Ate.Workflows.WorkflowJson;

internal static partial class VisualChecks
{
    internal static async Task TemperatureWorkflow(string root,string adapter,string templateFile,string sourceFile,bool http=false)
    {
        var template=From<WorkflowTemplate>(RunPackage.ReadSnapshot(templateFile,128<<10,default));
        // The independent caller owns the fixture. Only descriptors and selected
        // citations go through the MCP adapter. Studio has no source file API.
        var original=File.ReadAllBytes(sourceFile);
        string text=System.Text.Encoding.UTF8.GetString(original).ReplaceLineEndings("\n");
        var store=WorkflowStore.Create(root,"温度计比对",template);
        using var session=new StudioShare(root,()=>{},workflow:store,propose:true,allowRequirements:true);
        async Task<IToolCaller> Connect()
        {
            if (http)
            {
                var (url,token)=await StartHttp(session,adapter);
                var peer=new HttpPeer(url,token);
                await ApproveHttp(session,peer);
                return peer;
            }
            var stdio=new Adapter(adapter,session);
            await stdio.Initialize();
            await stdio.List();
            session.Approve();
            return stdio;
        }
        using var client=await Connect();
        var version=(await client.Call("ate_context",new{})).GetProperty("version").GetString();
        var route=(await client.Call("ate_workflow_guide",new{version,route="comparison"})).GetProperty("routes")[0];
        Check(route.GetProperty("available").GetBoolean() && route.GetProperty("steps").GetArrayLength()==7,"custom route");
        var start=await client.Call("ate_workflow_task",new{version});
        Check(!start.GetProperty("needsLocalReview").GetBoolean() && !start.TryGetProperty("gate",out _),
            "future pre-generation gate does not block input");
        var first=start.GetProperty("next");
        Check(first.GetProperty("tool").GetString()=="ate_source_register","start with external metadata");
        var reference=new {id="D1",title="温度计比对练习",edition="示例",sha256=Hash(original)};
        var registration=new {version,revision=1,operation="register",items=new[]{reference}};
        var registered=await client.Call("ate_source_register",registration);
        Check(registered.GetProperty("state").GetString()=="SOURCES_REGISTERED","register standard");
        await client.Call("ate_source_register",registration);
        var task=await client.Call("ate_workflow_task",new{version});
        Check(task.GetProperty("revision").GetInt32()==2 && task.GetProperty("next").GetProperty("tool").GetString()=="ate_requirement_propose",
            "idempotent registration and next tool");
        string Quote(string clause) => text.Split('\n').Single(line => line.StartsWith(clause,StringComparison.Ordinal));
        var req=new {id="err",title="铂电阻示值误差",method="被检示值减参考温度",conditions="0 °C 与 100 °C",criterion="各点示值误差均在允许区间内",
            fields=new {sensor="铂电阻"},range=new{low=-0.5,high=0.5,unit="°C"},
            sources=new[]{"5.1","6.1"}.Select(clause => new {source="D1",clause,quote=Quote(clause)})};
        var reply=await client.Call("ate_requirement_propose",new{version,revision=2,operation="extract",items=new[]{req}});
        Check(reply.GetProperty("state").GetString()=="DRAFT_STORED","temperature requirement");
        store.Decide(3,false,"err",ReviewStatus.Approved,"核对原文");
        var items=new[]{
            new {id="zero",requirement="err",recipe=1,title="零度点",group="zero",fields=new {point="0 °C"}},
            new {id="hot",requirement="err",recipe=2,title="百度点",group="hot",fields=new {point="100 °C"}}};
        var drafts=await client.Call("ate_flow_from_recipe",new{version,revision=4,operation="plan",items});
        Check(drafts.GetProperty("state").GetString()=="DRAFT_STORED","temperature recipes");
        store.Decide(5,true,"zero",ReviewStatus.Approved,"");
        store.Decide(6,true,"hot",ReviewStatus.Approved,"");
        var request=new {version,revision=7,operation="generate",layout="ByGroup"};
        Check((await client.Call("ate_project_generate",request)).GetProperty("code").GetString()=="INVALID_DRAFT","template gate");
        var awaiting=await client.Call("ate_workflow_task",new{version});
        Check(awaiting.GetProperty("needsLocalReview").GetBoolean() && awaiting.GetProperty("gate").GetProperty("id").GetString()=="direction",
            "gate is active before generation");
        store.SignGate(7,"direction","已核对误差方向");
        await client.Call("ate_project_generate",request with {revision=8});
        var preview=session.DecideGeneration("generate",true)!;
        Check(preview.Outputs.Length==2,"two independent domain projects");
        foreach (var result in preview.Outputs)
        {
            var id=result.Mapping.Single().Id;
            var batch=await VisualRun.Execute(root,result.Project,[new("A","TEMP-"+id)],default);
            string verdict=batch.Results.Single().Verdict.ToString();
            Check(verdict==(id=="zero"?"Pass":"Fail"),"temperature verdict "+id+" "+verdict);
            Console.WriteLine(id+" "+verdict);
        }
    }

    private static async Task WorkflowProtocol(string root,string adapter)
    {
        var store=ExampleWorkflow(root);
        using var session=new StudioShare(root,()=>{},workflow:store,propose:true,allowRequirements:true);
        using var client=new Adapter(adapter,session);
        await client.Initialize();
        Check((await client.List()).Length==0,"workflow connection withheld");
        session.Approve();
        var tools=await client.List();
        Check(tools.Contains("ate_workflow_guide") && tools.Contains("ate_flow_from_recipe") &&
            tools.Contains("ate_source_register") && !tools.Contains("ate_document_read") && !tools.Contains("ate_simulate") && !tools.Contains("ate_test_propose"),"workflow capability list");
        string version=(await client.Call("ate_context",new{})).GetProperty("version").GetString()!;
        string Value(JsonElement e,string property) => e.GetProperty(property).GetString()!;
        string State(JsonElement e) => Value(e,"state");
        string Code(JsonElement e) => Value(e,"code");
        var guide=await client.Call("ate_workflow_guide",new{version});
        Check(guide.GetProperty("routes").GetArrayLength()==4 && guide.GetRawText().Contains("reviewRequirements"),"predefined routes");
        var workflow=await client.Call("ate_workflow_read",new{version});
        var oversized=new {version,revision=1,operation="big",items=new[]{new{id="tooLong",title=new string('x',265000)}}};
        Check(Code(await client.Call("ate_source_register",oversized))=="REQUEST_TOO_LARGE" && store.Current.Revision==1,
            "oversize submission leaves connection intact");
        Check(workflow.GetProperty("sources").GetArrayLength()==2 && !workflow.GetProperty("originalFilesRead").GetBoolean() && !workflow.GetRawText().Contains(root) &&
            workflow.GetProperty("template").GetProperty("recipes").GetArrayLength()==1,"metadata and domain recipes");
        const string register="ate_source_register";
        Check(Code(await client.Call(register,new{version,revision=1,operation="swap",items=new[]{new{id="D1",title="更换来源"}}}))=="INVALID_DRAFT",
            "client cannot replace registered sources");
        foreach (var field in new[]{"path","url","text","pages","verified"})
        {
            var bad=new Dictionary<string,object>{{"id","D3"},{"title","示例"},{field,"injected"}};
            Check(Code(await client.Call(register,new{version,revision=1,operation="bad",items=new[]{bad}}))=="INVALID_EDIT",
                "registration rejects "+field);
        }
        Check(store.Current.Revision==1 && store.Current.Sources.Length==2,"no unsolicited file or verification data");
        Check(Code(await client.Call("ate_document_read",new{version,source="D1",page=1,offset=0,count=5}))=="OUT_OF_SCOPE","no reader");
        var proposal=new {version,revision=1,operation="extract1",items=JsonSerializer.SerializeToElement(new[]{RequirementA(),RequirementB()},Json)};
        const string requirements="ate_requirement_propose";
        Check(State(await client.Call(requirements,proposal))=="DRAFT_STORED","store requirements");
        Check(State(await client.Call(requirements,proposal))=="DRAFT_STORED" && store.Current.Revision==2,"retry");
        Check(Code(await client.Call(requirements,proposal with {revision=2}))=="OPERATION_CONFLICT","body changed");
        Check(Code(await client.Call(requirements,proposal with {operation="stale"}))=="STALE_BASE","old revision refused");
        Check(Code(await client.Call(requirements,new {version,revision=2,operation="approve",items=proposal.items,approved=true}))=="INVALID_EDIT",
            "no injected approval");
        var recipe=new {version,revision=2,operation="plan",items=new[]{
            new{id="f1",requirement="R1",recipe=1,group="same"},new{id="f2",requirement="R2",recipe=1,group="same"}}};
        Check(Code(await client.Call("ate_flow_from_recipe",recipe))=="INVALID_DRAFT","cannot plan pending clauses");
        var task=await client.Call("ate_workflow_task",new{version});
        Check(Value(task.GetProperty("next"),"stage")=="reviewRequirements","stop at review");
        store.Decide(2,false,"R1",ReviewStatus.Approved,"");
        store.Decide(3,false,"R2",ReviewStatus.Approved,"");
        Check(Code(await client.Call(requirements,proposal with {operation="revapproved",revision=4}))=="INVALID_DRAFT","immutable approval");
        Check(State(await client.Call("ate_flow_from_recipe",recipe with {revision=4}))=="DRAFT_STORED","store two candidate flows");
        var read=await client.Call("ate_flow_read",new{version,offset=0,count=1});
        Check(read.GetProperty("more").GetBoolean() && read.GetProperty("total").GetInt32()==2,"read confirmed requirements and draft flows");
        Check((await client.Call("ate_flow_check",new{version,flow="f2"})).GetProperty("valid").GetBoolean(),"static flow check");
        store.Decide(5,true,"f1",ReviewStatus.Rejected,"空载不能用扫描工况");
        var review=await client.Call("ate_flow_review",new{version,offset=0,count=2});
        Check(Value(review.GetProperty("items")[0],"note")=="空载不能用扫描工况","feedback returned");
        var revisionItems=new[]{new {id="f1",title="空载复核",requirements=new[]{"R1"},steps=new object[]{
            new{id="idle",action="SetCurrent",title="空载",value=0},
            new{id="reading",action="MeasureV",title="读取输出电压"},
            new{id="judge",action="CheckV",title="检查",input="reading",rule="R1"}}}};
        var revision=new {version,revision=6,operation="rev",items=revisionItems};
        Check(Code(await client.Call("ate_flow_propose",revision))=="USE_MATCHING_FLOW_OPERATION","explicit revision");
        Check(State(await client.Call("ate_flow_revise",revision))=="DRAFT_STORED","revise rejected flow");
        Check(store.Current.Flows[0].Status==ReviewStatus.Pending && store.Current.Flows[0].Draft.Steps.Length==3,"reapproval required");
        var generate=new {version,revision=7,operation="generate",layout="Combined"};
        Check(Code(await client.Call("ate_project_generate",generate))=="INVALID_DRAFT","no approved flows");
        store.Decide(7,true,"f1",ReviewStatus.Approved,"");
        Check(State(await client.Call("ate_project_generate",generate with {revision=8}))=="LOCAL_REVIEW_REQUIRED" &&
            session.PendingGeneration(8) is ("generate",var previewRequest) && previewRequest.Outputs[0].Mapping.Length==1 &&
            session.PendingGeneration(7)==null,"only display a matching preview and operation");
        store.Decide(8,true,"f2",ReviewStatus.Approved,"");
        Check(session.PendingGeneration(8)==null && session.PendingGeneration(9)==null,"hide superseded generation links");
        bool stale=false;
        try { session.DecideGeneration("generate",true); } catch (InvalidOperationException) {stale=true;}
        Check(stale && State(await client.Call("ate_proposal",new{operation="generate"}))=="SUPERSEDED","stale preview cannot apply");
        Check(State(await client.Call("ate_project_generate",generate with {revision=9,operation="again",layout="Separate"}))=="LOCAL_REVIEW_REQUIRED",
            "second preview");
        var accepted=session.DecideGeneration("again",true);
        Check(accepted?.Outputs.Length==2 && State(await client.Call("ate_proposal",new{operation="again"}))=="PREVIEW_ACCEPTED","accepted locally");
        var reopened=WorkflowStore.Open(root,store.Current.Id);
        Check(WorkflowStore.ResumePreview(reopened.Current)?.Outputs.Length==2,"restore accepted preview after reopening");
        Check(Value((await client.Call("ate_workflow_task",new{version})).GetProperty("next"),"state")=="PREVIEW_ACCEPTED","do not repeat completed step");
        var covered=await client.Call("ate_coverage",new{version,offset=0,count=2});
        Check(covered.GetProperty("items").EnumerateArray().All(i => i.GetProperty("covered").GetBoolean()),"coverage reaches both requirements");
        session.Dispose();
        using var limited=new StudioShare(root,()=>{},workflow:WorkflowStore.Open(root,store.Current.Id));
        using var reader=new Adapter(adapter,limited,waitForApproval:true);
        await reader.Discover();
        var firstList=reader.List();
        await Task.Delay(350);
        Check(!firstList.IsCompleted,"independent client can wait for first discovery");
        limited.Approve();
        var scope=await firstList;
        Check(scope.Contains("ate_workflow_read") && !scope.Contains("ate_document_read") && !scope.Contains("ate_source_register") &&
            !scope.Contains("ate_requirement_propose") && !scope.Contains("ate_project_generate"),"read only surface");
        string other=Value(await reader.Call("ate_context",new{}),"version");
        Check(Value((await reader.Call("ate_workflow_task",new{version=other})).GetProperty("next"),"stage")=="done","new grant resumes decision");
        Check(Code(await reader.Call("ate_workflow_read",new{version}))=="STALE_BASE","grant revision isolated");
        var headers=await reader.Call("ate_requirement_read",new{version=other,offset=0,count=2});
        Check(headers.GetProperty("items").GetArrayLength()==2 && headers.GetProperty("items")[0]
            .GetProperty("draft").GetProperty("sources")[0].GetProperty("quote").GetString()==FirstClause,"authorized citation");
        Check(Code(await reader.Call(register,new{version=other,revision=reopened.Current.Revision,operation="invent",items=Array.Empty<object>()}))=="OUT_OF_SCOPE",
            "hidden tool cannot be invoked");
        using var plansOnly=new StudioShare(root,()=>{},workflow:reopened,propose:true);
        using var planner=new Adapter(adapter,plansOnly);
        await planner.Initialize();
        await planner.List();
        plansOnly.Approve();
        var subset=await planner.List();
        Check(subset.Contains("ate_flow_propose") && !subset.Contains("ate_requirement_propose") && !subset.Contains(register),
            "plan-only scope");
        var limitedVersion=Value(await planner.Call("ate_context",new{}),"version");
        Check(Code(await planner.Call(requirements,proposal with {version=limitedVersion}))=="OUT_OF_SCOPE","no cross-role proposal");
        var pending=new {version=limitedVersion,revision=reopened.Current.Revision,operation="decline",layout="Combined"};
        Check(State(await planner.Call("ate_project_generate",pending))=="LOCAL_REVIEW_REQUIRED","review new request");
        Check(plansOnly.DecideGeneration("decline",false)==null && State(await planner.Call("ate_proposal",new {operation="decline"}))=="REJECTED",
            "engineer declines output");
        var declined=WorkflowStore.Open(root,store.Current.Id);
        Check(WorkflowStore.ResumePreview(declined.Current)==null && WorkflowGuide.Next(declined.Current,subset,null).State=="REJECTED",
            "rejection survives reconnection without a preview");
    }

    private sealed class WorkflowPage(PcsWorkspace app,Border area)
    {
        Grid Root() => (Grid)area.Child!;
        ScrollViewer Column(int column)
        {
            var data=(Grid)((Border)Root().Children[2]).Child!;
            return (ScrollViewer)((Border)data.Children[column]).Child!;
        }
        internal static IEnumerable<Control> Tree(Control element)
        {
            if (!element.Visible) yield break;
            yield return element;
            if (element is ContainerControl group)
                foreach (var child in group.Children)
                    foreach (var c in Tree(child)) yield return c;
        }
        internal IEnumerable<T> Fields<T>(int column) => Tree(column<0?Root().Children[0]:Column(column)).OfType<T>();
        internal void CheckCardCorners(string row)
        {
            app.Ui.WaitForIdle();
            var link=Fields<Button>(1).First(b=>b.Text.StartsWith(row,StringComparison.Ordinal));
            var card=(Border)link.Parent!.Parent!;
            var bounds=card.WindowBounds;
            var pixels=app.Ui.Screenshot();
            var window=app.Ui.Window;
            int width=(int)window.PixelSize.Width;
            float scale=window.Scale;
            // Follow the arc between both straight edges. At fractional scales the
            // antialiased pixels on opposite sides need not fall on one diagonal.
            int span=(int)MathF.Ceiling((card.CornerRadius+1)*scale);
            int edge=(int)MathF.Ceiling(card.BorderThickness*scale);
            bool Connected(int x,int y,int dx,int dy)
            {
                var seen=new bool[span+1,span+1];
                var next=new Queue<(int X,int Y)>();
                for (int j=0;j<=edge;j++) next.Enqueue((span,j));
                while (next.TryDequeue(out var p))
                {
                    if (p.X<0 || p.Y>span || seen[p.X,p.Y]) continue;
                    seen[p.X,p.Y]=true;
                    // The red channel of the border is 215, both fills are >=242.
                    if (pixels[4*((y+dy*p.Y)*width+x+dx*p.X)]>=240) continue;
                    if (p.Y==span && p.X<=edge) return true;
                    next.Enqueue((p.X-1,p.Y));
                    next.Enqueue((p.X-1,p.Y+1));
                    next.Enqueue((p.X,p.Y+1));
                }
                return false;
            }
            foreach (int dx in new[]{1,-1})
            foreach (int dy in new[]{1,-1})
            {
                int x=dx>0?(int)MathF.Floor(bounds.X*scale):(int)MathF.Ceiling(bounds.Right*scale)-1;
                int y=dy>0?(int)MathF.Floor(bounds.Y*scale):(int)MathF.Ceiling(bounds.Bottom*scale)-1;
                Check(Connected(x,y,dx,dy),$"{row} missing outline at {x},{y} (scale {scale}, bounds {bounds})");
            }
        }
        internal void Press(int column,string starts)
        {
            app.Ui.WaitForIdle();
            var b=Fields<Button>(column).FirstOrDefault(b => b.Text.StartsWith(starts,StringComparison.Ordinal)) ??
                throw new Exception(starts+" / "+string.Join(";",Fields<Button>(column).Select(x=>x.Text))+" / "+app.Desk.Status);
            if (column>=0) Column(column).BringIntoView(b);
            app.Click(b);
        }
    }

    internal static void TemperaturePreview(string root,string templateFile,bool capture)
    {
        using var app=new PcsWorkspace(root);
        var page=new WorkflowPage(app,app.Desk.Shell.Find<Border>("WorkflowArea"));
        var archive=Path.Combine(root,"temperature.zip");
        app.Desk.ChooseWorkflowTemplate=()=>templateFile;
        app.Desk.ChooseWorkflowExport=(_,_)=>archive;
        app.Desk.ShowWorkflows();
        page.Press(0,"温度计比对");
        page.Press(-1,"04");
        page.Press(2,"恢复已接受的预览");
        Check(page.Fields<Button>(1).Count(b=>b.Text=="打开为新工程")==2 &&
            page.Fields<TextBlock>(1).Any(t=>t.Text.Contains("_hot")) && page.Fields<TextBlock>(1).Any(t=>t.Text.Contains("_zero")),
            "restored grouped preview in Studio "+app.Desk.Status);
        if (capture) app.Capture("workflow-temperature");
        page.Press(2,"导出全部工程");
        using (var zip=System.IO.Compression.ZipFile.OpenRead(archive))
        {
            using var trace=zip.GetEntry("trace.json")!.Open();
            using var parsed=JsonDocument.Parse(trace);
            var map=parsed.RootElement;
            Check(map.GetProperty("projects").GetArrayLength()==2 &&
                map.GetProperty("coverage")[0].GetProperty("flows").GetArrayLength()==2,"two flows traced to one requirement");
            foreach (var project in map.GetProperty("projects").EnumerateArray())
            {
                var file=project.GetProperty("name").GetString()+".atevis";
                using var reader=zip.GetEntry(file)!.Open();
                using var memory=new MemoryStream();
                reader.CopyTo(memory);
                Check(Hash(memory.ToArray())==project.GetProperty("digest").GetString(),"export digest "+file);
            }
        }
        // Reopen and edit an accepted flow, then walk the domain gate via actual controls.
        page.Press(-1,"03");
        page.Press(1,"编辑流程");
        page.Fields<TextBox>(1).Single(x=>x.AccessibleName=="流程名称").Text="零度点复验";
        page.Press(2,"保存流程草稿");
        page.Press(2,"确认流程");
        page.Press(-1,"04");
        Check(!page.Fields<Button>(2).Any(b=>b.Text=="检查并生成预览") &&
            !page.Fields<Button>(1).Any(b=>b.Text=="打开为新工程"),"revision retires preview and reopens gate");
        page.Fields<TextBox>(2).Single(x=>x.AccessibleName=="复核意见").Text="已复核两个温度点的误差方向";
        page.Press(2,"完成本机复核");
        page.Press(2,"检查并生成预览");
        Check(page.Fields<Button>(1).Count(b=>b.Text=="打开为新工程")==2,"regenerate after local review");
        page.Press(-1,"新建与继续");
        page.Press(1,"导入自定义模板");
        page.Press(1,"新建空白工作流");
        Check(app.Desk.Workflows!.Store!.Current.Template.Id=="temperature" &&
            !page.Fields<Button>(2).Any(b=>b.Text=="完成本机复核"),"template imported without premature gate");
        page.Press(-1,"返回工程");
    }

    private static void WorkflowUi(string root,string adapter,string[] args)
    {
        Directory.CreateDirectory(root);
        bool capture=args.Contains("--capture");
        var backend=args.Contains("--win32")?BackendKind.Win32:BackendKind.Offscreen;
        var api=args.Contains("--software")?GraphicsApi.None:GraphicsApi.Auto;
        using var app=new PcsWorkspace(root,backend:backend,graphicsApi:api);
        var window=app.Ui.Window;
        var info=window.Info;
        Console.WriteLine($"Workflow UI: {info.Backend}, renderer={info.Renderer}, api={info.GraphicsApi}, "+
            $"present={window.PresentationMode}, scale={window.Scale}, rounded={window.Policy.EnableRoundedCorners}");
        if (api==GraphicsApi.None)
            Check(info.Backend==backend && info.Renderer==RendererKind.Software && info.GraphicsApi==GraphicsApi.None &&
                info.Supports(BackendCapabilities.SoftwareRaster) && window.Policy.IsSoftware && window.Policy.EnableRoundedCorners,
                "requested CPU rasterizer with rounded corners");
        var desk=app.Desk;
        var original=desk.Project;
        string archive=Path.Combine(root,"reviewed.zip");
        desk.ChooseWorkflowExport=(_,_)=>archive;
        desk.ShowWorkflows();
        var workspace=desk.Workflows ?? throw new Exception("workflow window "+desk.Status);
        var area=desk.Shell.Find<Border>("WorkflowArea");
        var page=new WorkflowPage(app,area);
        IEnumerable<T> Fields<T>(int column) => page.Fields<T>(column);
        TextBox Field(string name,int column=1) => Fields<TextBox>(column).Single(b => b.AccessibleName==name);
        void Press(int column,string starts) => page.Press(column,starts);
        if (capture) app.Capture("workflow-home");
        Press(1,"直流电源");
        Press(1,"新建空白工作流");
        var store=workspace.Store ?? throw new Exception("create workflow "+desk.Status);
        Check(store.Current.Sources.Length==0,"blank workflow");
        if (capture) app.Capture("workflow-sources");
        Press(1,"高级连接");
        if (capture) app.Capture("workflow-mcp");
        Press(1,"允许登记来源");
        var share=workspace.Share??throw new Exception("missing workflow grant "+desk.Status);
        using var client=new Adapter(adapter,share);
        client.Initialize().GetAwaiter().GetResult();
        client.List().GetAwaiter().GetResult();
        if (capture) app.Capture("workflow-connect");
        Press(1,"批准工作流连接");
        JsonElement Call(string name,object args) => client.Call(name,args).GetAwaiter().GetResult();
        string version=Call("ate_context",new{}).GetProperty("version").GetString()!;
        var items=JsonSerializer.SerializeToElement(new[]{RequirementA(),RequirementB()},Json);
        var refs=JsonSerializer.SerializeToElement(ExampleSources(),Json);
        Call("ate_source_register",new{version,revision=1,operation="sources",items=refs});
        Check(store.Current.Sources.Length==2,"independent caller registers external sources");
        Call("ate_requirement_propose",new{version,revision=2,operation="a",items});
        Press(1,"查看条款草稿");
        if (capture) app.Capture("workflow-requirements");
        Press(2,"确认条款");
        Press(0,"待确认    R2");
        Press(1,"编辑条款");
        if (capture) app.Capture("workflow-edit");
        Check(Call("ate_workflow_task",new {version}).GetProperty("next").GetProperty("state").GetString()=="LOCAL_EDIT_IN_PROGRESS",
            "stop proposing while engineer is editing");
        var collision=new {version,revision=store.Current.Revision,operation="collision",
            items=JsonSerializer.SerializeToElement(new[]{RequirementB() with {Title="并发修改"}},Json)};
        Check(Call("ate_requirement_propose",collision).GetProperty("code").GetString()=="LOCAL_EDIT_IN_PROGRESS" &&
            store.Current.Requirements[1].Draft.Title==RequirementB().Title,"preserve local edits");
        Press(1,"增加引用");
        Check(Fields<TextBox>(1).Count(b => b.AccessibleName=="条款号或定位信息")==2,"additional source panel");
        Press(1,"移除此引用");
        Check(Fields<TextBox>(1).Count(b => b.AccessibleName=="条款号或定位信息")==1,"remove extra citation");
        Field("试验方法").Text="按负载点逐次读取";
        Press(2,"保存条款草稿");
        Press(2,"确认条款");
        Check(store.Current.Requirements.All(r => r.Status==ReviewStatus.Approved) &&
            store.Current.Requirements[1].Draft.Method=="按负载点逐次读取","UI manual edit and approve "+desk.Status);
        var plans=new[]{new{id="F01",requirement="R1",recipe=1},new{id="F02",requirement="R2",recipe=1}};
        Call("ate_flow_from_recipe",new{version,revision=store.Current.Revision,operation="b",items=plans});
        Press(-1,"03");
        Field("审核意见或拒绝原因",2).Text="工况不适用";
        Press(0,"下一项待处理");
        Check(Field("审核意见或拒绝原因",2).Text=="","review comments scoped to selected flow");
        Press(0,"待确认    F01");
        Check(Field("审核意见或拒绝原因",2).Text=="工况不适用","preserved unsent review comment");
        Press(2,"拒绝流程");
        Press(0,"待确认    F02");
        var filter=Fields<ComboBox>(0).Single(b => b.AccessibleName=="筛选审核状态");
        filter.SelectedIndex=1;
        app.Ui.WaitForIdle();
        Check(!Fields<Button>(0).Any(b=>b.Text.StartsWith("已拒绝")) && Fields<Button>(0).Any(b=>b.Text.StartsWith("待确认    F02")),
            "pending-only review");
        Fields<ComboBox>(0).Single(b => b.AccessibleName=="筛选审核状态").SelectedIndex=0;
        app.Ui.WaitForIdle();
        if (capture) app.Capture("workflow-review");
        page.CheckCardCorners("编辑步骤 repeat");
        foreach (var (width,height) in new[]{(800,480),(1024,600),(1440,900)})
        {
            app.Ui.Window.RequestResize(width,height);
            app.Ui.WaitForIdle();
            var rows=Fields<Button>(1).Where(b=>b.Text.StartsWith("编辑步骤 ")).ToArray();
            Check(rows.Length==5 && rows[0].AccessibleName?.Contains("循环 3 次，步骤 02–05")==true &&
                rows[2].AccessibleName?.Contains("重复 1 次，步骤 04–05")==true &&
                rows[3].AccessibleName?.Contains("属于 03 重复测量（repeat）")==true &&
                rows[4].AccessibleName?.Contains("属于 03 重复测量（repeat）")==true &&
                rows.All(b=>b.WindowBounds.X>=0 && b.WindowBounds.Right<=width && b.WindowBounds.Height>34),
                "nested step hierarchy and click targets at "+width);
            // A domain action may have the same label as its step in the wide layout.
            var steps=store.Current.Flows[1].Draft.Steps;
            var titles=rows.Select((row,i)=>WorkflowPage.Tree(row).OfType<TextBlock>()
                .First(t=>t.Text==steps[i].Title)).ToArray();
            Check(titles.Length==5 && titles[1].WindowBounds.X>titles[0].WindowBounds.X+20 &&
                titles[1].WindowBounds.X==titles[2].WindowBounds.X && titles[3].WindowBounds.X>titles[2].WindowBounds.X+20 &&
                titles[3].WindowBounds.X==titles[4].WindowBounds.X,"two clear, aligned indentation levels at "+width);
            if (capture && width!=1440) app.Capture("workflow-review-"+width);
            foreach (var button in Fields<Button>(-1))
                Check(button.WindowBounds.X>=0 && button.WindowBounds.Right<=width+1 && button.WindowBounds.Width>30,
                    "workflow navigation reachable "+button.Text+" at "+width);
        }
        Press(1,"编辑步骤 repeat");
        if (capture) app.Capture("workflow-step");
        Check(!Fields<TextBox>(1).Any(b=>b.AccessibleName is "单位" or "条件分支下限"),"only applicable repeat parameters");
        Field("数值或重复次数").Text="3";
        Press(2,"保存步骤");
        Check(Fields<Button>(1).Single(b=>b.Text.StartsWith("编辑步骤 repeat ")).Text.Contains("重复 3 次"),"refresh group count after edit");
        Press(2,"确认流程");
        Check(store.Current.Flows[0].Status==ReviewStatus.Rejected && store.Current.Flows[1].Status==ReviewStatus.Approved &&
            store.Current.Flows[1].Draft.Steps.First(s=>s.Id=="repeat").Value==3,"reviewed candidate "+desk.Status);
        Call("ate_project_generate",new{version,revision=store.Current.Revision,operation="output",layout="Combined"});
        Press(-1,"MCP");
        Press(1,"查看流程 F02");
        Check(Fields<TextBlock>(1).Any(t=>t.Text.StartsWith("流程 F02 ")),"inspect flow before accepting the request");
        Press(-1,"MCP");
        Press(1,"接受并查看生成预览");
        Check(ReferenceEquals(original,desk.Project),"preview never changes open project");
        Press(1,"查看流程 F02，要求 R2");
        Check(Fields<TextBlock>(1).Any(t=>t.Text.StartsWith("流程 F02 ")),"select flow from project mapping");
        Press(2,"查看覆盖与生成");
        Check(Fields<Button>(1).Count(b=>b.Text=="打开为新工程")==1 && ReferenceEquals(original,desk.Project),
            "return to accepted preview without opening or regenerating");
        Press(1,"仅看未覆盖");
        Check(Fields<Button>(1).Any(b=>b.Text.StartsWith("查看要求 R1")) && !Fields<Button>(1).Any(b=>b.Text.StartsWith("查看要求 R2")),
            "uncovered requirements filter leaves rejected mapping visible");
        Press(1,"显示全部要求");
        if (capture) app.Capture("workflow-output");
        page.CheckCardCorners("查看要求 R1");
        page.CheckCardCorners("查看要求 R2");
        Console.WriteLine("Workflow outlines: 12 corners checked (step table, R1 and R2)");
        Press(2,"导出全部工程");
        Check(File.Exists(archive),"export reviewed workflow "+desk.Status);
        Press(1,"打开为新工程");
        Check(!area.Visible && share.Closed && desk.Project.Blocks.Count(n => n.Kind==BlockKind.Group)==1 &&
            desk.Project.Blocks.Single(n=>n.Kind==BlockKind.Repeat).Value==3,"workflow loaded without rejected flow "+desk.Status);
        desk.ShowWorkflows();
        Press(0,"产品检测方案");
        Check(desk.Workflows!.Store?.Current.Id==store.Current.Id,"continue workflow after closing UI");
        Press(-1,"审核记录");
        Check(Fields<TextBlock>(1).Any(t=>t.Text.Contains("接受预览")),"local approvals in timeline");
        Press(-1,"01");
        Press(1,"修改来源或换版");
        Field("版本（可选）").Text="2027";
        Press(2,"确认换版并重新复核");
        var changed=desk.Workflows.Store!.Current;
        Check(changed.Requirements.All(r=>r.Status==ReviewStatus.Outdated) && changed.Flows[0].Status==ReviewStatus.Rejected &&
            changed.Flows[1].Status==ReviewStatus.Outdated && changed.Generation==null,"source edition invalidates approvals, not rejections");
        Press(-1,"02");
        Check(!Fields<Button>(2).Any(b=>b.Text=="确认条款"),"cannot reconfirm without reviewing the new source");
        Press(-1,"返回工程");
        // Smallest supported window, purely local path, no client and no source upload.
        app.Ui.Window.RequestResize(800,480);
        app.Ui.WaitForIdle();
        desk.ShowWorkflows();
        app.Ui.WaitForIdle();
        Field("工作流名称").Text="本机审核练习";
        Press(1,"新建空白工作流");
        Press(1,"手工登记来源");
        Field("标准编号或名称").Text="练习规范";
        Press(2,"保存来源");
        Press(1,"手工增加条款");
        Field("测项标题").Text="直流输出";
        Field("条款号或定位信息").Text="5.1";
        Field("原文摘录（请对照原件）").Text=FirstClause;
        Field("试验方法").Text="记录电压";
        Field("判据或记录要求").Text="在上下限内";
        Field("下限").Text="4.95";
        Field("上限").Text="5.05";
        Field("限值单位").Text="V";
        Fields<ComboBox>(1).Single(b=>b.AccessibleName=="数值依据").SelectedIndex=1;
        Press(2,"保存条款草稿");
        Press(2,"确认条款");
        Press(2,"测量直流电压");
        Press(2,"确认流程");
        Press(-1,"04");
        Press(2,"检查并生成预览");
        Check(Fields<Button>(1).Any(b=>b.Text=="打开为新工程") && desk.Workflows!.Share==null,
            "manual path generates a preview without client at minimum size "+desk.Status);
        if (capture) app.Capture("workflow-compact");
        Press(-1,"返回工程");
    }
}
