using System.Text.Json;
using Ate.Collaboration;
using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void FlowReview(string root,string adapter)
    {
        using var app = new PcsWorkspace(root);
        var desk = app.Desk;
        app.Button("New");
        desk.ShowCollaboration();
        var area = desk.Shell.Find<Border>("Collaboration");
        void Press(string label)
        {
            app.Ui.WaitForIdle();
            var button = WorkflowPage.Tree(area).OfType<Button>().Single(b => b.Text == label);
            var view = WorkflowPage.Tree(area).OfType<ScrollViewer>().FirstOrDefault(v => WorkflowPage.Tree(v).Contains(button));
            view?.BringIntoView(button);
            app.Click(button);
        }
        Press("允许编排流程，仅静态检查");
        var session = desk._share ?? throw new Exception("share did not open "+desk.Status);
        using var client = new Adapter(adapter,session);
        client.Initialize().GetAwaiter().GetResult();
        client.List().GetAwaiter().GetResult();
        Press("批准本次本机连接");
        var version = client.Call("ate_context",new {}).GetAwaiter().GetResult().GetProperty("version").GetString();
        var request = new { version,operation="add",reason="增加数值报告",actions=new object[]
        {
            new { op="insert",node="x",kind="Constant",title="常量",value=1,unit="V",parent="",after="" },
            new { op="insert",node="record",kind="Report",title="结果",input="x",unit="V",parent="",after="x" }
        }};
        client.Call("ate_test_propose",request).GetAwaiter().GetResult();
        Check(session.Pending=="add" && desk.Project.Blocks.Length==0,"review leaves editor unchanged");
        Press("应用整组");
        Check(desk.Project.Blocks.Length==2 && session.Closed,"one local commit and close grant "+desk.Status);
        Press("返回工作区");
        app.Button("Undo");
        Check(desk.Project.Blocks.Length==0,"single undo for all changes");
        app.Button("Redo");
        Check(desk.Project.Blocks.Length==2,"single redo");
        app.Button("Undo");

        app.Page("产品模板");
        app.Choose("Board","上电与关断 · 设备占用块");
        var original=desk.Project.Program!.Items.Single().DeviceRanges();
        desk.ShowCollaboration();
        Press("允许设备占用块提案");
        var resources=desk._share ?? throw new Exception("resource share did not open "+desk.Status);
        using var editor=new Adapter(adapter,resources);
        editor.Initialize().GetAwaiter().GetResult();
        editor.List().GetAwaiter().GetResult();
        Press("批准本次本机连接");
        version=editor.Call("ate_context",new {}).GetAwaiter().GetResult().GetProperty("version").GetString();
        const string ranges="power setV judge\ncheck supplyOff zero";
        editor.Call("ate_device_blocks_propose",new {version,operation="power_review_1",item="Cycle",ranges})
            .GetAwaiter().GetResult();
        Check(resources.Pending=="power_review_1" && desk.Project.Program.Items.Single().DeviceRanges()==original,"resource preview");
        Press("应用整组");
        Check(resources.Closed && desk.Project.Program.Items.Single().DeviceRanges()==ranges,"apply resources "+desk.Status);
        Press("返回工作区");
        app.Button("Undo");
        Check(desk.Project.Program.Items.Single().DeviceRanges()==original,"undo resource proposal");
    }

    private static async Task FlowCollaboration(string root,string adapter)
    {
        var blank = new VisualProject("Blank",[]);
        using var session = new StudioShare(root,()=>{},blank,propose:true,simulate:true,flow:true,evidence:true);
        using var client = new Adapter(adapter,session);
        await client.Initialize();
        session.Approve();
        var tools = await client.List();
        Check(tools.Contains("ate_catalog") && tools.Contains("ate_evidence"),"flow tool discovery");
        var context = await client.Call("ate_context",new {});
        string version = context.GetProperty("version").GetString()!;
        var catalog = await client.Call("ate_catalog",new { version });
        Check(catalog.GetProperty("kinds").EnumerateArray().Any(k => k.GetProperty("kind").GetString()=="Ratio") &&
            !catalog.GetRawText().Contains("Script"),"safe flow catalog");
        Check(!(await client.Call("ate_check",new { version })).GetProperty("valid").GetBoolean(),"blank project can be repaired");
        const string propose = "ate_test_propose";
        string State(JsonElement result) => result.GetProperty("state").GetString()!;
        string Code(JsonElement result) => result.GetProperty("code").GetString()!;
        object[] actions =
        [
            new { op="insert",node="amps",kind="Sweep",parent="",after="",title="负载扫描",points=new[] { 0,.5,1 },unit="A" },
            new { op="insert",node="load",kind="Load",parent="amps",after="",title="设置负载",input="amps" },
            new { op="insert",node="meter",kind="Read",parent="amps",after="load",title="测量" },
            new { op="insert",node="test",kind="Check",parent="amps",after="meter",title="电压",input="meter",low=4.95,high=5.05,unit="V" },
            new { op="insert",node="branch",kind="IfFail",parent="amps",after="test",title="异常时",input="test" },
            new { op="insert",node="leave",kind="Break",parent="branch",after="",title="退出" }
        ];
        var request = new { version,operation="sweep",actions,reason="模拟负载扫描" };
        Check(State(await client.Call(propose,request))=="LOCAL_REVIEW_REQUIRED" && session.Description.Contains("新增 test"),"create from blank");
        Check(State(await client.Call(propose,request))=="LOCAL_REVIEW_REQUIRED","idempotent flow edit");
        Check(Code(await client.Call(propose,request with { reason="conflict" }))=="OPERATION_CONFLICT","ordered edit conflict");
        Check((await client.Call("ate_read",new { version })).GetProperty("nodes").GetArrayLength()==0,"proposal leaves original unchanged");
        Check((await client.Call("ate_check",new { version,proposal="sweep" })).GetProperty("valid").GetBoolean(),"validate candidate");
        var run = new { version,operation="first",proposal="sweep",station="D" };
        Check(Code(await client.Call("ate_simulate",run with {station="Z"}))=="UNSUPPORTED_RUN","no station fallback");
        Check(State(await client.Call("ate_simulate",run))=="LOCAL_REVIEW_REQUIRED","approve exact candidate");
        try { session.DecideJob("different",true); throw new Exception("stale approval accepted"); }
        catch (InvalidOperationException) { }
        session.DecideJob("first",true);
        await session.Worker.WaitAsync(TimeSpan.FromSeconds(42));
        var job = await client.Call("ate_job",new {operation="first"});
        Check(State(job)=="FAIL" && job.GetProperty("execution").GetString()=="Completed" &&
            job.GetProperty("failures").GetInt32()==1,"completed simulation with failed reading "+job);
        var evidence = new { version,operation="first",offset=0,count=40 };
        JsonElement Steps(JsonElement result) => result.GetProperty("steps");
        var first = Steps(await client.Call("ate_evidence",evidence));
        var readings = first.EnumerateArray().Where(s => s.GetProperty("Node").GetString()=="test").ToArray();
        Check(readings.Length==3 && Math.Abs(readings[1].GetProperty("Value").GetDouble()-4.92)<1e-9 &&
            readings[1].GetProperty("Axes")[0].GetProperty("Value").GetDouble()==.5 &&
            readings[2].GetProperty("State").GetString()=="Skipped" && readings[2].GetProperty("Value").ValueKind==JsonValueKind.Null,
            "actual failure, axis position and skipped reading");
        Check(Code(await client.Call("ate_evidence",evidence with { count=41 }))=="OUT_OF_SCOPE","simulation page limit");
        Check(Code(await client.Call("ate_evidence",evidence with { operation="sweep" }))=="OUT_OF_SCOPE","no evidence from a proposal ID");
        async Task<JsonElement> Revise(string operation,params object[] changes) =>
            await client.Call(propose,new { version,operation,actions=changes,basedOn="sweep",reason="调整流程" });
        Check(Code(await Revise("broken",new {op="update",node="meter",title="candidate"},
            new {op="remove",node="meter"}))=="INVALID_EDIT","atomic rejection of dangling reference");
        Check(Code(await Revise("script",new {op="insert",node="bad",kind="Script",parent="",after="",title="script"}))=="INVALID_EDIT",
            "reject script nodes");
        Check(Code(await Revise("move",new {op="move",node="amps",parent="branch",after=""}))=="INVALID_EDIT","reject circular parent");
        Check(Code(await Revise("extra",new {op="update",node="test",code="unexpected"}))=="INVALID_EDIT","unknown field");
        Check(session.Pending=="sweep","invalid revision preserves prior candidate");
        Check(State(await Revise("revised",new {op="update",node="test",low=4.8},
            new {op="remove",node="branch"},
            new {op="insert",node="power",kind="Multiply",title="功率",input="meter",inputB="amps",parent="amps",after="test"},
            new {op="move",node="power",parent="amps",after="meter"}))=="LOCAL_REVIEW_REQUIRED","revise based on evidence");
        Check(session.Description.Contains("新增 power") && !session.Description.Contains("新增 leave"),"diff against original blank");
        Check(State(await client.Call("ate_proposal",new {operation="sweep"}))=="SUPERSEDED","supersession");
        Check(Code(await client.Call("ate_simulate",run with {operation="stale"}))=="UNSUPPORTED_RUN","old snapshot cannot run");
        Check(State(await client.Call("ate_simulate",run with {operation="second",proposal="revised"}))=="LOCAL_REVIEW_REQUIRED","new approval");
        session.DecideJob("second",true);
        await session.Worker.WaitAsync(TimeSpan.FromSeconds(42));
        Check(session.JobState=="PASS","candidate passes after revision "+session.JobState);
        Check(Steps(await client.Call("ate_evidence",evidence)).GetRawText()==first.GetRawText(),"first evidence remains bound to first candidate");
        VisualProject? applied = null;
        session.Decide("revised",true,p => applied=p);
        Check(blank.Blocks.Length==0 && applied!.Blocks.Length==5 && applied.Blocks[3] is { Id:"power",Unit:"W" } &&
            applied.Blocks[4].Low==4.8 && applied.Blocks[2].Title=="测量","only final candidate applied");
        var bound = VisualExamples.LoadSweep();
        bound = bound with { Blocks=bound.Blocks.Select(b => b.Id=="test" ? b with { Spec="spec" } : b).ToArray() };
        Reject(() => { using var denied = new StudioShare(root,()=>{},bound,propose:true,flow:true); });
        var longSweep = new VisualProject("Sweep",[
            new("repeat",BlockKind.Repeat,"循环",Value:64,Unit:"1"),
            new("meter",BlockKind.Read,"测量","repeat",Unit:"V"),
            new("test",BlockKind.Check,"判定","repeat","meter",Low:4.9,High:5.1,Unit:"V")
        ]);
        using var longSession = new StudioShare(root,()=>{},longSweep,propose:true,simulate:true,flow:true,evidence:true);
        using var pages = new Adapter(adapter,longSession);
        await pages.Initialize();
        longSession.Approve();
        version = (await pages.Call("ate_context",new {})).GetProperty("version").GetString()!;
        var sample = new { version,operation="many",station="A" };
        await pages.Call("ate_simulate",sample);
        longSession.DecideJob("many",true);
        await longSession.Worker.WaitAsync(TimeSpan.FromSeconds(45));
        Check(longSession.JobState=="PASS","long session "+longSession.JobState);
        var page = await pages.Call("ate_evidence",new {version,operation="many",offset=160,count=40});
        Check(page.GetProperty("total").GetInt32()==192 && !page.GetProperty("more").GetBoolean() &&
            Steps(page).GetArrayLength()==32 && Steps(page)[31].GetProperty("Axes")[0].GetProperty("Index").GetInt32()==63,
            "final short page preserves the original loop position");
        await pages.Call("ate_simulate",sample with {operation="cancel"});
        longSession.DecideJob("cancel",true);
        var stopping = await pages.Call("ate_cancel",new {operation="cancel"});
        Check(State(stopping) is "STOPPING" or "CANCELLED","stop in progress");
        await longSession.Worker.WaitAsync(TimeSpan.FromSeconds(10));
        Check(State(await pages.Call("ate_cancel",new {operation="cancel"}))=="CANCELLED","confirmed cancellation "+longSession.JobState);
        Check(Code(await pages.Call("ate_evidence",new {version,operation="cancel",offset=0,count=1}))=="OUT_OF_SCOPE",
            "cancelled trial cannot reuse older evidence");
        var candidate = new { version,operation="invalidArithmetic",reason="验证除数为零时的执行状态",actions=new object[]
        {
            new {op="insert",node="zero",kind="Constant",title="零",value=0,unit="V",parent="",after="repeat"},
            new {op="insert",node="bad",kind="Divide",title="除法",unit="1",input="zero",inputB="zero",parent="",after="zero"}
        }};
        Check(Code(await pages.Call(propose,candidate))=="INVALID_EDIT","binary output unit is inferred");
        candidate.actions[1]=new {op="insert",node="bad",kind="Divide",title="除法",input="zero",inputB="zero",parent="",after="zero"};
        Check(State(await pages.Call(propose,candidate))=="LOCAL_REVIEW_REQUIRED","static checks separate from runtime value failures");
        await pages.Call("ate_simulate",new {version,operation="divZero",proposal="invalidArithmetic",station="A"});
        longSession.DecideJob("divZero",true);
        await longSession.Worker.WaitAsync(TimeSpan.FromSeconds(45));
        var failed = await pages.Call("ate_evidence",new {version,operation="divZero",offset=193,count=1});
        Check(failed.TryGetProperty("steps",out var failedSteps) && failedSteps[0].GetProperty("State").GetString()=="Error" &&
            failedSteps[0].GetProperty("Value").ValueKind==JsonValueKind.Null,"runtime arithmetic fault "+failed);
        Console.WriteLine("MCP blank project, ordered edits, scoped trial evidence, revision and local application passed");
    }
}
