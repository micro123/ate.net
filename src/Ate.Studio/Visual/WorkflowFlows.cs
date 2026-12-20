using System.Globalization;
using Ate.Workflows;
using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

internal sealed partial class WorkflowWorkspace
{
    private void SelectFlow(string id)
    {
        _filter=0;
        _flow=id;
        _view=View.Flows;
        _index=Math.Max(0,Array.FindIndex(Store!.Current.Flows,f => f.Draft.Id==id))/PageSize;
        Show();
    }

    private void FromRecipe(TestRequirement requirement,int at)
    {
        var t=_shown.Template;
        string id=NextId("F",_shown.Flows.Select(f => f.Draft.Id));
        var draft=t.Instantiate(at,requirement,id);
        Store!.Propose(_shown.Revision,new[]{draft},"recipe");
        _preview=null;
        SelectFlow(id);
        Message("配方已生成待审流程。请核对示例参数和领域字段。");
    }

    private void NewFlow(TestRequirement r) =>
        EditFlow(new(NextId("F",_shown.Flows.Select(f => f.Draft.Id)),r.Title,[r.Id],[]));

    private void CreateFlow(TestRequirement[] approved)
    {
        WorkflowStore.RequireGates(_shown,"design");
        Editing=true;
        Frame();
        _body.Add(Title("新建测试流程","先选一条已确认的要求。创建草稿后，可关联更多要求并编辑步骤。"));
        var source=Pick(_body,"已确认的要求",approved.Select(r => r.Id+"   "+r.Title).ToArray(),
            Array.FindIndex(approved,r => r.Id==_requirement));
        var recipe=Pick(_body,"流程配方",["手工编排",.._shown.Template.Recipes.Select(r => r.Title)]);
        _aside.Add(Heading("创建方式"),Button("创建流程草稿",() =>
        {
            if (recipe.SelectedIndex==0) NewFlow(approved[source.SelectedIndex]);
            else FromRecipe(approved[source.SelectedIndex],recipe.SelectedIndex-1);
        },true,true),Button("取消编辑",Show,editor:true),Text("配方中的读数和工况仅用于仿真。请在确认前逐项核对。"));
        _body.Add(Heading("设计指引"),Text(_shown.Template.Design));
        foreach (var example in _shown.Template.Recipes)
            _body.Add(RecipePreview(example));
    }

    private void Flows()
    {
        var entries=_shown.Flows;
        var approved=_shown.Requirements.Where(r => r.Status==ReviewStatus.Approved).Select(r => r.Draft).ToArray();
        var current=Queue(entries,_flow,f=>f.Id,f=>f.Title,f=>$"{f.Steps.Length} 步   ·   {f.Requirements.Length} 条要求",id=>_flow=id);
        _nav.Add(Divider(),approved.Length==0 ? Button("先审核测试要求",() => Change(View.Requirements))
            : Button("新建流程草稿",() => CreateFlow(approved)));
        if (current==null)
        {
            if (entries.Length==0) _body.Add(Title("还没有测试流程","从已确认要求创建流程草稿，也可让独立客户端提交候选。"),
                Button("查看测试要求",() => Change(View.Requirements)));
            _aside.Add(Heading("设计指引"),Text(_shown.Template.Design));
            return;
        }
        var flow=current.Draft;
        _flow=flow.Id;
        string group=flow.Group==""?"未分组":"工程组 "+flow.Group;
        _body.Add(Columns("*,104",Title(flow.Title,$"流程 {flow.Id}  ·  第 {current.Revision} 版  ·  {Author(current.Author)}  ·  {group}"),
            Button("编辑流程",() => EditFlow(flow))));
        if (flow.Missing!="") _body.Add(Box(Label("待补资料    "+flow.Missing,14,Caution),Sand,10,false));
        ShowFields(_body,_shown.Template.FlowFields,flow.Fields);
        var requirements=flow.Requirements.Select(key => _shown.Requirements.Single(r => r.Draft.Id==key)).ToArray();
        foreach (var link in requirements)
        {
            var r=link.Draft;
            string limit=r.RecordOnly?"仅记录":r.Range is { } range?$"{range.Low:R} – {range.High:R} {range.Unit}":"待补充";
            var summary=Stack(6,Columns("*,auto",Label($"要求 {r.Id}    {r.Title}",15,Accent),
                link.Status==ReviewStatus.Approved?Label(limit,17,Positive):StatusTag(link.Status)),
                Label(string.Join("   ·   ",new[]{r.Conditions,r.Method,r.Criterion}.Where(v => v!="")),14,Body));
            var binding=Row($"查看要求 {r.Id}  {r.Title}",() => SelectRequirement(link),summary);
            binding.NormalColor=Selection;
            binding.BorderColor=SelectionBorder;
            _body.Add(binding);
        }
        _body.Add(Columns("*,88,96",Section("sequence",$"测试步骤  ·  {flow.Steps.Length}"),
            Button("增加步骤",() => EditStep(flow,null)),Button("编辑 JSON",() => EditSteps(flow))));
        if (flow.Steps.Length==0) _body.Add(Text("请添加第一个步骤。"));
        else _body.Add(StepTable(flow));
        _body.Add(Section("files","审核依据"));
        foreach (var r in requirements.Select(i => i.Draft))
        {
            var citations=Stack(7);
            foreach (var a in r.Sources)
            {
                var doc=_shown.Sources.Single(s=>s.Id==a.Source);
                citations.Add(Label($"{r.Id}    {doc.Title}  {doc.Edition}    ·    {Locator(a)}",13,Muted),Text(a.Quote));
            }
            _body.Add(Box(citations));
        }
        string? problem=WorkflowRules.Problem(() => WorkflowRules.Flow(_shown,flow,true));
        Review(true,flow.Id,current.Revision,current.Status,current.Note,problem);
        _aside.Add(Divider(),Section("check","静态检查"));
        _aside.Add(problem==null ? Badge("检查通过",Positive,Mint) : Badge("待修正",Negative,Rose),
            Label("检查引用、步骤顺序、单位和限值绑定，未执行测试。",13,Muted),
            Button("查看覆盖与生成",() => Change(View.Output)));
    }

    private static string StepDetails(PlanStep step,BlockKind? kind)
    {
        var parts=new List<string>();
        if (step.Input!="") parts.Add("输入 "+step.Input+(step.InputB==""?"":"、"+step.InputB));
        if (step.Value!=null && kind!=BlockKind.Repeat) parts.Add(step.Value.Value.ToString("R",CultureInfo.InvariantCulture));
        if (step.Points!=null) parts.Add(Points(step.Points));
        if (step.Low!=null || step.High!=null) parts.Add($"[{step.Low:R}, {step.High:R}]");
        if (step.Unit!="") parts.Add(step.Unit);
        if (step.Rule!="") parts.Add("判据 "+step.Rule);
        return string.Join("   ·   ",parts);
    }

    private static string Points(double[] values) => string.Join(", ",values.Select(n => n.ToString("R",CultureInfo.InvariantCulture)));

    private void SaveFlow(TestFlow flow)
    {
        var saved=Store!.Propose(_shown.Revision,new[]{flow},"local");
        _preview=null;
        SelectFlow(flow.Id);
        Message($"已保存 · r{saved.Revision}   此流程需重新确认");
    }

    private void EditFlow(TestFlow flow)
    {
        Editing=true;
        Frame();
        _body.Add(Heading("编辑流程 · "+flow.Id));
        var title=Input(_body,"流程名称",flow.Title);
        var links=Input(_body,"关联要求编号（逗号分隔）",string.Join(", ",flow.Requirements));
        var group=Input(_body,"工程分组（英文、数字、下划线）",flow.Group);
        var missing=Input(_body,"待补资料",flow.Missing,72);
        var fields=EditFields(_body,_shown.Template.FlowFields,flow.Fields);
        _aside.Add(Heading("流程设置"),Text("更改关联后需逐项核对判定引用。未解决的步骤可作为草稿继续保存。"),
            Button("保存流程草稿",() => SaveFlow(flow with
            {
                Title=title.Text.Trim(),Group=group.Text.Trim(),Missing=missing.Text.Trim(),Fields=fields(),
                Requirements=links.Text.Split([',','，'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            }),true,true),Button("取消编辑",Show,editor:true));
        _body.Add(Text("已确认的要求",true));
        foreach (var r in _shown.Requirements.Where(r => r.Status==ReviewStatus.Approved))
            _body.Add(Text(r.Draft.Id+"   "+r.Draft.Title));
    }

    private void EditSteps(TestFlow flow)
    {
        Editing=true;
        Frame();
        _body.Add(Heading("编辑有序步骤 · "+flow.Id));
        var editor=JsonEditor(_body,"步骤 JSON",WorkflowJson.Describe(flow.Steps),510);
        _aside.Add(Button("保存全部步骤",() => SaveFlow(flow with {Steps=WorkflowJson.Parse<PlanStep[]>(editor.Text)}),true,true),
            Button("取消编辑",Show,editor:true),Text("每步至少填写 id、action 和 title。parent、input、inputB 填上游编号。判据 rule 引用条款编号。"));
        foreach (var action in _shown.Template.Catalog()) _aside.Add(Text(action.Key+"  "+action.Title));
    }

    private static Func<string> Reference(Panel panel,string label,string empty,string value,IEnumerable<(string Id,string Title)> choices)
    {
        var options=choices.ToList();
        if (value!="" && options.All(o => o.Id!=value)) options.Add((value,"待修正"));
        var select=Pick(panel,label,[empty,..options.Select(item => item.Id+"   "+item.Title)],
            options.FindIndex(item=>item.Id==value)+1);
        return () => select.SelectedIndex<=0?"":options[select.SelectedIndex-1].Id;
    }

    private void EditStep(TestFlow flow,PlanStep? prior)
    {
        Editing=true;
        Frame();
        var catalog=_shown.Template.Catalog();
        var step=prior ?? new PlanStep(NextId("s",flow.Steps.Select(s => s.Id)),catalog[0].Key,"");
        var labels=catalog.Select(a => a.Title+" · "+a.Key).ToList();
        int selected=Array.FindIndex(catalog,a => a.Key==step.Action);
        if (selected<0) { selected=labels.Count; labels.Add("未登记 · "+step.Action); }
        _body.Add(Title(prior==null?"新增流程步骤":"编辑步骤",flow.Title+"    /    "+step.Id));
        var info=Stack(9);
        var definition=Stack(9);
        var id=Input(info,"步骤编号",step.Id);
        id.IsReadOnly=prior!=null;
        var title=Input(definition,"步骤标题",step.Title);
        var action=Pick(info,"领域动作",[..labels],selected);
        var parent=Reference(definition,"所属步骤","流程顶层",step.Parent,
            flow.Steps.Where(s => s!=prior).Select(s=>(s.Id,s.Title)));
        _body.Add(Box(Columns("*,*",info,definition),Surface,13,false),Section("limits","动作参数"));
        var before=flow.Steps.TakeWhile(s => s!=prior).Select(s=>(s.Id,s.Title)).ToArray();
        var optional=new Dictionary<string,Panel>();
        Panel Field(string key)
        {
            var panel=Stack(6);
            optional.Add(key,panel);
            _body.Add(panel);
            return panel;
        }
        var input=Reference(Field("input"),"输入步骤","不使用输入",step.Input,before);
        var inputB=Reference(Field("inputB"),"第二输入","不使用第二输入",step.InputB,before);
        var value=Input(Field("value"),"数值或重复次数",step.Value?.ToString("R",CultureInfo.InvariantCulture)??"");
        var unit=Input(Field("unit"),"单位",step.Unit);
        var points=Input(Field("points"),"扫描点（逗号分隔）",Points(step.Points??[]));
        var rule=Reference(Field("rule"),"判据条款","不绑定判据",step.Rule,
            flow.Requirements.Select(key=>(key,_shown.Requirements.Single(r=>r.Draft.Id==key).Draft.Title)));
        var low=Input(Field("low"),"条件分支下限",step.Low?.ToString("R",CultureInfo.InvariantCulture)??"");
        var high=Input(Field("high"),"条件分支上限",step.High?.ToString("R",CultureInfo.InvariantCulture)??"");
        var hint=Label("",14,Muted);
        _body.Add(hint);
        var note=Input(_body,"依据或仿真假设",step.Note,72);
        bool Has(string key)=>optional[key].Visible;
        void Describe()
        {
            bool known=action.SelectedIndex>=0 && action.SelectedIndex<catalog.Length;
            var a=known?catalog[action.SelectedIndex]:null;
            var kind=a==null?default:WorkflowTemplate.Kind(a);
            string[] parameters=a==null?[]:WorkflowTemplate.Parameters(kind);
            foreach (var (key,panel) in optional)
                panel.Visible=!known || parameters.Contains(key) || parameters.Contains(key+"?");
            hint.Visible=true;
            if (a==null) { hint.Text="此动作尚未登记，请改用模板内的动作。"; return; }
            string fixedUnit=a.Unit!=""?a.Unit:WorkflowTemplate.FixedUnit(kind);
            if (fixedUnit!="") optional["unit"].Visible=false;
            var parts=new List<string>();
            if (a.Role!="") parts.Add(a.Role+"（仿真）");
            if (kind==BlockKind.Repeat) parts.Add("请填写正整数次数");
            else if (fixedUnit!="") parts.Add("固定单位 "+fixedUnit);
            if (Has("input") && Has("value") && kind is BlockKind.Load or BlockKind.Supply)
                parts.Add("输入步骤和数值二选一");
            if (Has("rule")) parts.Add(kind==BlockKind.Report?"仅记录条款使用报告步骤":"限值由确认条款自动带入");
            if (!optional.Values.Any(p=>p.Visible)) parts.Add("此动作无需额外参数");
            hint.Text=string.Join("   ·   ",parts);
            hint.Visible=parts.Count>0;
        }
        action.SelectionChanged+=(_,_) => Describe();
        Describe();
        _aside.Add(Heading("保存更改"),
            Button("保存步骤",() =>
            {
                var edited=new PlanStep(id.Text.Trim(),action.SelectedIndex>=catalog.Length?step.Action:catalog[action.SelectedIndex].Key,
                    title.Text.Trim(),parent(),Has("input")?input():"",Has("inputB")?inputB():"",Has("value")?Numeric(value):null,
                    Has("unit")?unit.Text.Trim():"",!Has("points")||string.IsNullOrWhiteSpace(points.Text)?null:
                        points.Text.Split([',','，']).Select(v=>double.Parse(v,NumberStyles.Float,CultureInfo.InvariantCulture)).ToArray(),
                    Has("rule")?rule():"",Has("low")?Numeric(low):null,Has("high")?Numeric(high):null,note.Text.Trim());
                SaveFlow(flow with {Steps=EditTree(flow.Steps,prior,edited,0)});
            },true,true),Button("取消编辑",Show,editor:true),
            Label("切换动作后仅保存当前动作的参数。更改所属步骤会将整组移到新父项末尾。",13,Muted));
        if (prior!=null)
        {
            void ChangeTree(int direction) => SaveFlow(flow with {Steps=EditTree(flow.Steps,prior,null,direction)});
            var confirm=Stack(7,Label("删除后该步骤及子项将从草稿移除。",14,Negative),
                RejectButton("确认删除整组",() => ChangeTree(0),editor:true));
            confirm.Visible=false;
            _aside.Add(Divider(),Heading("调整步骤"),
                Label("以下操作使用已保存的步骤及子项，不包含当前表单的修改。",13,Muted),
                Columns("*,*",Button("整组上移",() => ChangeTree(-1),editor:true),
                    Button("整组下移",() => ChangeTree(1),editor:true)),
                RejectButton("删除此步骤及子项",() => confirm.Visible=!confirm.Visible,editor:true),confirm);
        }
        _aside.Add(Divider(),Heading("关联条款"));
        foreach (var link in flow.Requirements)
        {
            var r=_shown.Requirements.Single(r=>r.Draft.Id==link).Draft;
            _aside.Add(Label(r.Id+"   "+r.Title,15),Text(r.Range is { } limit?$"{limit.Low:R} – {limit.High:R} {limit.Unit}":r.Criterion));
        }
    }

    internal static PlanStep[] EditTree(PlanStep[] source,PlanStep? old,PlanStep? edited,int direction)
    {
        var steps=source.ToList();
        int End(int at)
        {
            var group=new HashSet<string>{steps[at].Id};
            int i=at+1;
            while (i<steps.Count && group.Contains(steps[i].Parent)) group.Add(steps[i++].Id);
            return i;
        }
        int start=old==null?steps.Count:steps.IndexOf(old);
        int size=old==null?0:End(start)-start;
        var part=steps.GetRange(start,size);
        steps.RemoveRange(start,size);
        if (edited!=null)
        {
            if (part.Count==0) part.Add(edited); else part[0]=edited;
            if (old?.Parent!=edited.Parent)
            {
                int owner=steps.FindIndex(s => s.Id==edited.Parent);
                if (edited.Parent!="" && owner<0) throw new InvalidDataException("新父项不存在或属于当前子树");
                start=owner<0?steps.Count:End(owner);
            }
        }
        else if (direction==0) return [..steps];
        else
        {
            int sibling=direction<0?steps.FindLastIndex(s => s.Parent==old!.Parent && steps.IndexOf(s)<start)
                :start<steps.Count && steps[start].Parent==old!.Parent?start:-1;
            if (sibling<0) throw new InvalidDataException("没有可交换的同级步骤");
            start=direction<0?sibling:End(sibling);
        }
        steps.InsertRange(start,part);
        return [..steps];
    }
}
