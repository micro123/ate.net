using System.IO.Compression;
using System.Text.Json;
using Ate;
using Ate.Collaboration;
using Ate.Visual;
using Ate.Workflows;
using static Ate.Workflows.WorkflowJson;

internal static partial class VisualChecks
{
    private const string FirstClause="5.1 空载电压应在 4.95 V 至 5.05 V 之间。";
    private const string SecondClause="5.2 带载电压应在 4.90 V 至 5.10 V 之间。";
    private const string Method="6.1 设置负载后测量输出端电压。";
    private static TestRequirement RequirementA() => new("R1","空载电压",
        [new("D1","5.1",FirstClause,1),new("D2","6.1",Method)],"读取输出电压","空载","在规定区间内",new(4.95,5.05,"V"));
    private static TestRequirement RequirementB() => new("R2","带载电压",
        [new("D1","5.2",SecondClause,2)],"分点测量","带载","每点检查",new(4.90,5.10,"V"));
    private static WorkflowSource[] ExampleSources() => [new("D1","测试规范","2026"),new("D2","试验方法","1.0")];
    private static WorkflowStore ExampleWorkflow(string root,WorkflowTemplate? template=null) =>
        WorkflowStore.Create(root,"直流供电审核",template??WorkflowTemplate.Power,ExampleSources());

    internal static void Workflows(string root,string adapter,string[] args)
    {
        Directory.CreateDirectory(root);
        WorkflowReferences(Path.Combine(root,"sources"));
        WorkflowTransitions(Path.Combine(root,"review"));
        WorkflowDomains(Path.Combine(root,"domain"));
        WorkflowRestrictions(Path.Combine(root,"gates"));
        WorkflowStepScopes();
        WorkflowLaunch(root,adapter);
        WorkflowProtocol(Path.Combine(root,"mcp"),adapter).GetAwaiter().GetResult();
        WorkflowUi(Path.Combine(root,"desktop"),adapter,args);
        Console.WriteLine("workflow checks passed (external sources, templates, review, persistence, generation, simulation, MCP, Studio)");
    }

    private static void WorkflowReferences(string root)
    {
        var sources=ExampleSources();
        var store=WorkflowStore.Create(root,"空白工作流",WorkflowTemplate.General);
        Check(WorkflowStore.Open(root,store.Current.Id).Current.Sources.Length==0,"external files not required");
        Reject(() => store.Propose(1,new[]{RequirementA()},"mcp"));
        Reject(() => store.Register(1,[sources[0],sources[0] with { Id="d1" }],"mcp"));
        Reject(() => store.Register(1,[sources[0],sources[1] with { Sha256="abc" }],"mcp"));
        Reject(() => store.Register(1,[sources[0] with { Title="" }],"mcp"));
        Check(store.Current.Revision==1 && store.Current.Sources.Length==0,"atomic source batch");
        store.Register(1,[sources[0] with {Sha256=new string('f',64)},sources[1]],"mcp");
        Reject(() => store.Register(2,[sources[0] with { Edition="伪造版本" }],"mcp"));
        var link=RequirementA().Sources[0];
        foreach (var bad in new[] {link with { Page=0 }, link with { Clause="" }, link with { Quote="" }})
            Reject(() => store.Propose(2,new[]{RequirementA() with {Sources=[bad]}},"mcp"));
        store.Propose(2,[RequirementA()],"mcp");
        var book=WorkflowStore.Open(root,store.Current.Id).Current;
        Check(book.Sources[0].Sha256==new string('f',64) && book.Requirements[0].Draft.Sources[1].Page==null,
            "external digest and non-paginated locator persist");
        Check(book.Requirements[0].Status==ReviewStatus.Pending,"external text has no automatic approval");
    }

    private static void WorkflowTransitions(string root)
    {
        var session=ExampleWorkflow(root);
        var revision=session.Current.Revision;
        var a=RequirementA();
        var b=RequirementB();
        Reject(() => WorkflowRules.Requirement(session.Current,a with {Range=new(4.2,5.8,"V")},true));
        Reject(() => WorkflowRules.Requirement(session.Current,a with {Range=new(4.95,5.05,"V","suggestion")},true));
        Check(WorkflowStore.Label(root,session.Current.Id).Contains("直流供电审核"),"select saved workflow");
        Reject(() => session.Propose(revision,new[] {a,b with {Sources=[new("D3","5.2",SecondClause,1)]}},"mcp"));
        Check(session.Current.Revision==revision && session.Current.Requirements.Length==0,"batch of clauses rolls back");
        session.Propose(revision,[a,b],"mcp");
        var other=WorkflowStore.Open(root,session.Current.Id);
        var idle=new TestFlow("idle","空载",["R1"],[
            new("load","Load","设为空载",Value:0),new("v","MeasureV","读取电压"),new("limit","CheckV","检查电压",Input:"v",Rule:"R1")],"Power");
        var sweep=WorkflowTemplate.Power.Instantiate(0,b,"sweep") with {Group="Power"};
        Reject(() => session.Propose(session.Current.Revision,new[]{idle},"mcp"));
        void Decide(bool flow,string id,ReviewStatus state=ReviewStatus.Approved,string note="") =>
            session.Decide(session.Current.Revision,flow,id,state,note);
        Decide(false,a.Id);
        bool conflict=false;
        try {other.Decide(other.Current.Revision,false,b.Id,ReviewStatus.Approved,"");}
        catch(InvalidOperationException){conflict=true;}
        Check(conflict,"another instance cannot overwrite new approval");
        Decide(false,b.Id);
        Reject(() => session.Propose(session.Current.Revision,new[]{b},"mcp"));
        var extra=sweep with {Id="optional",Title="不适用的测点",Group="Optional"};
        session.Propose(session.Current.Revision,[idle,sweep,extra],"mcp");
        Decide(true,idle.Id);
        Reject(() => Decide(true,extra.Id,ReviewStatus.Rejected));
        Decide(true,extra.Id,ReviewStatus.Rejected,"本型号不适用");
        var before=WorkflowCompiler.Generate(session.Current,ProjectLayout.Combined);
        Check(before.Outputs.Single().Mapping.Single().Id=="idle","exclude rejected and pending");
        var modified=sweep with {Steps=sweep.Steps.Select(s => s.Action=="Repeat"?s with {Value=3}:s).ToArray()};
        session.Propose(session.Current.Revision,new[]{modified},"local");
        Decide(true,sweep.Id);
        var preview=WorkflowCompiler.Generate(session.Current,ProjectLayout.Combined);
        var output=preview.Outputs.Single();
        Check(output.Mapping.Length==2 && output.Project.Blocks.Count(s => s.Kind==BlockKind.Group)==2 &&
            output.Project.Blocks.Single(s => s.Kind==BlockKind.Repeat).Value==3,"edited version used");
        Check(output.Project.Blocks.Single(s => s.Id==output.Mapping[1].Nodes["test"]).Low==4.9,"confirmed threshold");
        var split=WorkflowCompiler.Generate(session.Current,ProjectLayout.Separate);
        Check(split.Outputs.Length==2 && split.Outputs[1].Mapping[0].Nodes["test"]==output.Mapping[1].Nodes["test"],"split stable mapping");
        Check(WorkflowCompiler.Generate(session.Current,ProjectLayout.ByGroup).Outputs.Length==1,"grouped");
        var batch=VisualRun.Execute(root,output.Project,[new("A","WF-A")],default).GetAwaiter().GetResult();
        Check(batch.Results.Single().Verdict==SimpleSharp.TestEngine.TestVerdict.Pass,"generated project simulated");
        string zipFile=Path.Combine(root,"output.zip");
        WorkflowCompiler.Export(session.Current,split,zipFile);
        using (var zip=ZipFile.OpenRead(zipFile))
        {
            Check(zip.Entries.Count==3,"all project files and manifest");
            using var trace=new StreamReader(zip.GetEntry("trace.json")!.Open());
            string json=trace.ReadToEnd();
            Check(json.Contains("\"originalFilesRead\": false") && json.Contains("external-manual") && !json.Contains(FirstClause) && json.Contains("5.2") &&
                json.Contains(split.Outputs[0].Project.Digest()),"trace maps source pages to project digests without full text");
            foreach (var item in split.Outputs)
            {
                string file=Path.Combine(root,item.Project.Name+".atevis");
                zip.GetEntry(item.Project.Name+".atevis")!.ExtractToFile(file);
                Check(VisualProject.Read(file).Digest()==item.Project.Digest(),"saved and reopened");
            }
        }
        session=WorkflowStore.Open(root,session.Current.Id);
        Check(session.Current.Flows[1].Status==ReviewStatus.Approved && session.Current.Flows[2].Note=="本型号不适用","persisted decisions");
        session.ReplaceSource(session.Current.Revision,new("D2","试验方法","2.0"));
        var changed=session.Current;
        Check(changed.Requirements[0].Status==ReviewStatus.Outdated && changed.Flows[0].Status==ReviewStatus.Outdated &&
            changed.Requirements[1].Status==ReviewStatus.Approved && changed.Flows[1].Status==ReviewStatus.Approved,"precise invalidation");
        Reject(() => WorkflowCompiler.Export(session.Current,preview,Path.Combine(root,"stale.zip")));
        Reject(() => Decide(false,a.Id));
        Check(WorkflowCompiler.Generate(WorkflowStore.Open(root,changed.Id).Current,ProjectLayout.Combined)
            .Outputs.Single().Mapping.Single().Id=="sweep","only unaffected approvals remain");
        session.Propose(changed.Revision,new[]{b with {Title="新工况"}},"local");
        Check(session.Current.Flows[1].Status==ReviewStatus.Outdated,"local edits invalidate related decisions");
        Reject(() => WorkflowCompiler.Generate(session.Current,ProjectLayout.Combined));
        string saved=Path.Combine(root,"workflows",changed.Id.ToString("N")+".ateflow");
        File.WriteAllText(saved,File.ReadAllText(saved).Replace("Approved","Rejected").Replace("Pending","Approved"));
        Reject(() => WorkflowStore.Open(root,changed.Id));
    }

    private static void WorkflowStepScopes()
    {
        var template=WorkflowTemplate.General with {Actions=[new("Samples","遍历样本","Sweep")]};
        PlanStep[] steps=[
            new("rated","Constant","额定值"),new("target","Constant","给定值"),
            new("actual","Samples","遍历数值",Points:[48.75,51.25]),
            new("diff","Subtract","差值","actual"),new("error","Ratio","误差","actual"),
            new("check","Check","检查","actual"),new("outside","Read","循环之外")];
        var rows=WorkflowWorkspace.StepScopes(template,steps);
        Check(rows.Select(r=>r.Step).SequenceEqual(steps) && rows.Select(r=>r.Depth).SequenceEqual([0,0,0,1,1,1,0]) &&
            rows[2].Group=="循环 2 次" && rows[2].Range=="步骤 04–06" && rows[2].Last==5 &&
            rows.Skip(3).Take(3).All(r=>r.Parent==rows[2]) && rows[6].Parent==null,
            "domain sweep spans exactly three sibling rows without moving adjacent roots");
        rows=WorkflowWorkspace.StepScopes(template,[
            new("g","Group","分组"),new("if","IfInside","条件","g"),new("n","Repeat","重复","if",Value:3),
            new("v","Read","记录","n"),new("after","Read","分支外","g"),new("end","Read","结束")]);
        Check(rows.Select(r=>r.Last).SequenceEqual([4,3,3,3,4,5]) && rows[1].Group=="条件分支" &&
            rows[2].Group=="重复 3 次" && rows[2].Range=="步骤 04" && rows[3].Depth==3 &&
            rows[4].Parent==rows[0],"last nested branch closes before its parent's next sibling");
        rows=WorkflowWorkspace.StepScopes(template,[
            new("a","Repeat","待修正",Value:1.5),new("b","Read","末项"),new("c","Read","父项已结束","a"),
            new("d","Read","父项非容器","b"),new("e","BadAction","父项不存在","missing"),
            new("f","Group","自引用","f"),new("g","Read","无关项")]);
        Check(rows[0].Last==0 && rows[0].Group=="次数待修正" && rows[0].Range=="缺少子步骤" &&
            rows.Skip(2).Take(4).All(r=>r.Broken && r.Parent==null) && !rows[^1].Broken,
            "malformed and unregistered steps stay editable without false ranges");
    }

    private static void WorkflowLaunch(string root,string adapter)
    {
        var instance=Guid.NewGuid();
        string executable=OperatingSystem.IsWindows()?"Ate.Studio.Mcp.exe":"Ate.Studio.Mcp";
        var path=Path.GetFullPath(adapter);
        var folder=Directory.GetParent(path)!;
        var adjacent=Path.Combine(folder.Parent!.Parent!.FullName,"Ate.Studio",folder.Name);
        var suggested=WorkflowWorkspace.Connection(adjacent,instance);
        var launch=JsonDocument.Parse(suggested.Config).RootElement.GetProperty("mcpServers").GetProperty("ate-workflow");
        Check(launch.GetProperty("args").EnumerateArray().Select(e=>e.GetString()).SequenceEqual(
                ["--instance",instance.ToString("N"),"--wait-for-approval"]),"independent client launch arguments");
        if (File.Exists(Path.Combine(folder.FullName,executable)) && folder.Parent.Name=="Ate.Studio.Mcp")
            Check(suggested.Located && launch.GetProperty("command").GetString()==Path.Combine(folder.FullName,executable),
                "find the paired adapter in sibling build or publish output");
        var missing=WorkflowWorkspace.Connection(root,instance);
        Check(!missing.Located && missing.Command.StartsWith(executable+" --instance "),"client config fallback");
    }

    private static void WorkflowRestrictions(string root)
    {
        var t=WorkflowTemplate.General with
        {
            RequireCoverage=true,
            Gates=[new("read","来源复核","核实版本","extract"),new("methods","方法复核","核实方法","design")],
            Routes=[new("inspectOnly","只读检查",[new("inspect","coverage"),new("coverage","done")])]
        };
        t.Check();
        Reject(() => (t with {Routes=[new("standard","覆盖系统路径",[new("inspect","done")])]}).Check());
        Reject(() => (t with {Routes=[new("bad","悬空引用",[new("inspect","missing")])]}).Check());
        Reject(() => (t with {Routes=[new("bad","循环",[new("inspect","design"),new("design","inspect")])]}).Check());
        Reject(() => (t with {Routes=[new("bad","无法到达",[new("inspect","done"),new("design","done")])]}).Check());
        Reject(() => (t with {Routes=[new("bad","没有审核环节",[new("inspect","done","stop")])]}).Check());
        var store=WorkflowStore.Create(root,"多条件要求",t);
        Reject(() => store.SignGate(1,"read","不可预签"));
        store.Register(1,ExampleSources(),"mcp");
        var first=RequirementA();
        var second=RequirementB() with {Range=null,RecordOnly=true,Criterion="记录峰值，不判合格"};
        Reject(() => store.Propose(2,[first,second],"mcp"));
        Reject(() => store.SignGate(2,"methods","越过前序审核"));
        store.SignGate(2,"read","核实版次与章节");
        Reject(() => store.Propose(3,new[]{first with {Range=new(1,2,"V","engineer")}},"mcp"));
        store.Propose(3,[first,second],"mcp");
        store.Decide(4,false,first.Id,ReviewStatus.Approved,"核对测点");
        store.Decide(5,false,second.Id,ReviewStatus.Approved,"单独记录");
        var plan=new TestFlow("joint","记录及判定",[first.Id,second.Id],[
            new("source","Read","仿真测量"),new("check","Check","核对",Input:"source",Rule:first.Id),
            new("record","Report","记录",Input:"source",Unit:"V",Rule:second.Id)]);
        Reject(() => store.Propose(6,[plan],"mcp"));
        store.SignGate(6,"methods","核对试验方法");
        Reject(() => WorkflowRules.Flow(store.Current,plan with {Steps=plan.Steps[..2]},true));
        Reject(() => WorkflowRules.Flow(store.Current,plan with {Steps=[..plan.Steps[..2],plan.Steps[2] with {Rule=first.Id}]},true));
        store.Propose(7,[plan],"mcp");
        Reject(() => WorkflowCompiler.Generate(store.Current,ProjectLayout.Combined));
        store.Decide(8,true,plan.Id,ReviewStatus.Approved,"核对记录项");
        var result=WorkflowCompiler.Generate(store.Current,ProjectLayout.Combined).Outputs.Single();
        Check(result.Mapping.Single().Judgments.Count==2 && result.Project.Blocks.Count(b=>b.Judge)==1,
            "two requirements bound to one flow with only one numerical judgment");
        store.Propose(9,[plan with {Id="other"}],"mcp");
        Reject(() => WorkflowCompiler.Generate(store.Current,ProjectLayout.Combined));
        store.Decide(10,true,"other",ReviewStatus.Rejected,"重复方案");
        Check(WorkflowCompiler.Generate(store.Current,ProjectLayout.Combined).Outputs.Single().Mapping.Length==1,
            "strict template requires pending disposition");
        store.Decide(11,false,first.Id,ReviewStatus.Pending,"重新核实");
        Check(store.Current.SignedGates.SequenceEqual(["read"]) && store.Current.Flows[0].Status==ReviewStatus.Outdated,
            "review changes retire only downstream signatures");
    }

    private static void WorkflowDomains(string root)
    {
        var t=WorkflowJson.Parse<WorkflowTemplate>(WorkflowJson.Describe(WorkflowTemplate.Wave));
        t.Check();
        Reject(() => (t with {Actions=[new("code","非法操作","Script")]}).Check());
        Reject(() => (t with {Actions=[new("read","错误单位","Read","A")]}).Check());
        var book=ExampleWorkflow(root,t);
        var r=RequirementA() with {Title="波形示例",Range=new(0.019,0.021,"V","engineer")};
        book.Propose(1,new[]{r},"local");
        book.Decide(2,false,"R1",ReviewStatus.Approved,"明确使用仿真波形");
        var draft=t.Instantiate(0,r,"wave");
        book.Propose(3,new[]{draft},"mcp");
        Reject(() => book.Decide(4,true,"wave",ReviewStatus.Approved,""));
        draft=draft with {Fields=new() {["channel"]="CH1"}};
        Reject(() => WorkflowRules.Flow(book.Current,draft with {Steps=[..draft.Steps,new("s","Read","越权动作")]},true));
        Reject(() => WorkflowRules.Flow(book.Current,draft with {Steps=draft.Steps.Select(s => s.Rule==""?s:s with {Low=-2}).ToArray()},true));
        book.Propose(4,new[]{draft},"local");
        book.Decide(5,true,"wave",ReviewStatus.Approved,"");
        Reject(() => WorkflowCompiler.Generate(book.Current,ProjectLayout.Combined));
        book.SignGate(6,"sampling","按演示幅值复算");
        var output=WorkflowCompiler.Generate(book.Current,ProjectLayout.Combined).Outputs.Single();
        Check(output.Project.Blocks.Any(b => b.Kind==BlockKind.Span),"domain mapping");
        var run=VisualRun.Execute(root,output.Project,[new("A","SIM-WAVE")],default).GetAwaiter().GetResult();
        Check(run.Results.Single().Verdict==SimpleSharp.TestEngine.TestVerdict.Pass,"signal recipe executed");
        book.Propose(7,new[]{draft with {Title="调整采样"}},"local");
        Check(book.Current.SignedGates.Length==0,"gate invalidation");
        var tree=new PlanStep[]{new("a","Group","甲"),new("b","Read","乙","a"),new("c","Group","丙"),new("d","Read","丁","c")};
        var moved=WorkflowWorkspace.EditTree(tree,tree[0],null,1);
        Check(moved.Select(s => s.Id).SequenceEqual(["c","d","a","b"]) &&
            WorkflowWorkspace.EditTree(moved,moved[2],null,-1).SequenceEqual(tree),"subtree ordering");
        Reject(() => WorkflowWorkspace.EditTree(tree,tree[0],tree[0] with { Parent="b" },0));
        Check(WorkflowWorkspace.EditTree(tree,tree[0],null,0).Length==2,"delete subtree");
    }
}
