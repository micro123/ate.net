using Ate.Visual;
using Ate.Workflows;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

internal sealed partial class WorkflowWorkspace
{
    // A draft can contain invalid references. Follow the compiler's contiguous
    // parent stack, never reorder steps or connect a row to a closed scope.
    internal sealed class StepScope(int index,PlanStep step,DomainAction? action,StepScope? parent)
    {
        internal readonly int Index=index, Depth=parent==null?0:parent.Depth+1;
        internal int Last=index;
        internal readonly StepScope? Parent=parent;
        internal readonly PlanStep Step=step;
        internal readonly DomainAction? Action=action;
        internal readonly BlockKind? Kind=action==null?null:WorkflowTemplate.Kind(action);
        internal bool Broken => Parent==null && Step.Parent!="";
        internal string Number => (Index+1).ToString("00");
        internal string? Group => Kind switch
        {
            BlockKind.Sweep => Step.Points is {Length:>0} points ? $"循环 {points.Length} 次" : "待填遍历值",
            BlockKind.Repeat => Step.Value is >=1 and <=128 && double.IsInteger(Step.Value.Value)
                ? $"重复 {Step.Value} 次" : "次数待修正",
            BlockKind.Group => "分组",
            BlockKind.IfFail or BlockKind.IfPass or BlockKind.IfInside or BlockKind.IfOutside => "条件分支",
            _ => null
        };
        internal string Range => Last==Index ? "缺少子步骤" :
            Last==Index+1 ? $"步骤 {Last+1:00}" : $"步骤 {Index+2:00}–{Last+1:00}";
    }

    internal static StepScope[] StepScopes(WorkflowTemplate template,PlanStep[] steps)
    {
        var catalog=template.Catalog().ToDictionary(a=>a.Key);
        var scopes=new StepScope[steps.Length];
        StepScope? parent=null;
        for (int i=0;i<steps.Length;i++)
        {
            var step=steps[i];
            while (parent!=null && parent.Step.Id!=step.Parent) parent=parent.Parent;
            var scope=scopes[i]=new(i,step,catalog.GetValueOrDefault(step.Action),parent);
            for (var outer=parent;outer!=null;outer=outer.Parent) outer.Last=i;
            if (!scope.Broken && scope.Group!=null) parent=scope;
        }
        return scopes;
    }

    // Each row draws its portion of the tree at its actual height. The last
    // child ends in an elbow, including when it starts a nested branch.
    private sealed class StepCell(StepScope scope,int pitch) : Grid
    {
        protected override void OnRender(RenderContext draw)
        {
            var ink=Color.FromRgb(0x4382BC);
            float h=Bounds.Height, y=Math.Min(18,h/2);
            float Rail(int depth) => depth*pitch+Math.Min(8,pitch/3);
            if (scope.Last>scope.Index) draw.FillRect(new(Rail(scope.Depth),h-8,2,8),ink);
            for (var item=scope;item.Parent is { } owner;item=owner)
            {
                bool more=item.Last<owner.Last;
                float x=Rail(owner.Depth);
                if (item==scope)
                {
                    draw.FillRect(new(x,0,2,more?h:y+1),ink);
                    draw.FillRect(new(x,y-1,Math.Max(3,scope.Depth*pitch-x-5),2),ink);
                }
                else if (more) draw.FillRect(new(x,0,2,h),ink);
            }
        }
    }

    private Border RecipePreview(FlowRecipe recipe)
    {
        var scopes=StepScopes(_shown.Template,recipe.Steps);
        var list=Stack(0);
        int pitch=Math.Clamp(90/Math.Max(1,scopes.Select(s=>s.Depth).DefaultIfEmpty().Max()),5,24);
        foreach (var scope in scopes)
        {
            var cell=new StepCell(scope,pitch) {Padding=new(scope.Depth*pitch,8,0,8),RowSpec="auto"};
            var title=Label(scope.Step.Title,14,scope.Group==null?Body:Accent);
            cell.Add(scope.Group is string group ? Stack(4,title,Label(group+"    "+scope.Range,13,Muted)) : title);
            list.Add(Columns("34,*",StudioUi.Marker(scope.Index+1,scope.Index>0,scope.Index+1<scopes.Length,Accent),cell));
        }
        return Box(Stack(8,Label(recipe.Title,16,Ink),list));
    }

    private Border StepTable(TestFlow flow)
    {
        var scopes=StepScopes(_shown.Template,flow.Steps);
        int depth=Math.Max(1,scopes.Max(s=>s.Depth));
        Panel Build(bool compact)
        {
            string columns=compact?"30,1.2*,1*,14":"30,1.55*,0.85*,1.55*,16";
            int pitch=Math.Clamp((compact?68:117)/depth,5,28);
            var header=compact
                ? Columns(columns,Label("序号",13,Muted),Label("步骤与动作",13,Muted),Label("参数与引用",13,Muted),new Border())
                : Columns(columns,Label("序号",13,Muted),Label("步骤",13,Muted),Label("动作",13,Muted),
                    Label("参数与引用",13,Muted),new Border());
            header.Padding=new(10,9);
            var table=Stack(0,Box(header,Surface,0,false));
            foreach (var scope in scopes)
            {
                var step=scope.Step;
                string? group=scope.Group;
                string action=scope.Action?.Title??"未登记";
                var number=Label(scope.Number,13,group==null?Muted:Paper);
                number.HorizontalAlignment=number.VerticalAlignment=Alignment.Center;
                Control ordinal=group==null ? number : new Border {Child=number,Height=24,CornerRadius=5,
                    BackgroundColor=Accent,VerticalAlignment=Alignment.Center};
                var title=Stack(3,Label(step.Title,15,group==null?Ink:Accent));
                var cell=new StepCell(scope,pitch) {Padding=new(scope.Depth*pitch,8,0,8)};
                cell.Add(title);
                var kind=Stack(4,Label(action,14,scope.Action==null?Negative:Body));
                string role=scope.Action?.Role is {Length:>0} r ? r+"（仿真）" : "";
                string subtitle=step.Id;
                if (compact) subtitle+="  ·  "+action;
                if (!compact && group!=null) subtitle+="  ·  "+scope.Range;
                title.Add(Label(subtitle,13,Muted));
                if (role!="") (compact?title:kind).Add(Label(role,13,Muted));
                if (group!=null)
                    (compact?title:kind).Add(Badge(compact?group+"  ·  "+scope.Range:group,Accent,Paper));
                if (scope.Broken) title.Add(Label("父项待修正  "+step.Parent,13,Negative));
                var detail=Stack(3);
                string values=StepDetails(step,scope.Kind);
                if (values!="") detail.Add(Label(values,14,Body));
                if (step.Note!="") detail.Add(Label(step.Note,13,Muted));
                if (detail.Children.Count==0) detail.Add(Label("—",14,Muted));
                kind.Margin=detail.Margin=new(0,8);
                var arrow=Mark(Symbol.Forward,Muted,14);
                var row=compact ? Columns(columns,ordinal,cell,detail,arrow) : Columns(columns,ordinal,cell,kind,detail,arrow);
                string name=$"编辑步骤 {step.Id}  {step.Title}，第 {scope.Number} 步，{action}";
                if (scope.Parent is { } parent) name+=$"，属于 {parent.Number} {parent.Step.Title}（{parent.Step.Id}）";
                if (scope.Broken) name+="，父项待修正 "+step.Parent;
                if (group!=null) name+=$"，{group}，{scope.Range}";
                var button=Row(name,() => EditStep(flow,step),row,flat:true);
                button.Padding=new(10,0);
                button.NormalColor=scope.Broken ? Rose : group!=null ? Tint : scope.Parent!=null ? Selection : Paper;
                button.HoverColor=Color.FromRgb(0xD8EBFF);
                table.Add(new Border {Height=1,BackgroundColor=Line},button);
            }
            return table;
        }
        bool compact=host.Bounds.Width<1150;
        var box=RowCard(Build(compact));
        box.Observe(Control.BoundsProperty,e =>
        {
            if (e.NewValue.Width<=0 || compact==(e.NewValue.Width<555)) return;
            compact=e.NewValue.Width<555;
            box.Child=Build(compact);
        });
        return box;
    }
}
