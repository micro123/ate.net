using System.Globalization;
using Ate.Workflows;
using SimpleSharp.Gui.Controls;

namespace Ate;

internal sealed partial class WorkflowWorkspace
{
    private static string NextId(string prefix,IEnumerable<string> ids)
    {
        var set=ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i=1;;i++) if (!set.Contains(prefix+i)) return prefix+i;
    }

    private int _filter;
    private const int PageSize=8;
    private readonly Dictionary<(bool Flow,string Id,int Revision),string> _comments=new();

    private static string Author(string actor) => actor switch
    {
        "mcp"=>"MCP 客户端","recipe"=>"模板配方","local"=>"本机编辑",_=>actor
    };

    private Reviewed<T>? Queue<T>(Reviewed<T>[] items,string current,Func<T,string> id,Func<T,string> title,
        Func<T,string> detail,Action<string> select)
    {
        int pending=items.Count(r => r.Status is ReviewStatus.Pending or ReviewStatus.Outdated);
        _nav.Add(Section(_view==View.Flows?"flow":"limits",_view==View.Flows?"流程列表":"测试要求"),
            Label($"已处理 {items.Length-pending} / {items.Length}    待处理 {pending}",13,Muted),Meter(items.Length-pending,items.Length));
        if (items.Length==0) return null;
        var statuses=Enum.GetValues<ReviewStatus>();
        bool Visible(Reviewed<T> item) => _filter==0 || item.Status==statuses[_filter-1];
        var filtered=items.Where(Visible).ToArray();
        var filter=new ComboBox {AccessibleName="筛选审核状态",Height=34,Items=["全部状态",..statuses.Select(s =>
            $"{State(s)}  ({items.Count(i => i.Status==s)})")],SelectedIndex=_filter};
        filter.SelectionChanged+=(_,_) =>
        {
            if (filter.SelectedIndex<0 || filter.SelectedIndex==_filter) return;
            _filter=filter.SelectedIndex;
            _index=0;
            Show();
        };
        _nav.Add(filter);
        if (filtered.Length==0)
        {
            _nav.Add(Label("此状态下没有记录。",14,Muted));
            _body.Add(Heading("已无匹配项"),Button("显示全部状态",() => {_filter=0; _index=0; Show();}));
            return null;
        }
        Pager(_nav,filtered.Length,PageSize);
        var page=filtered.Skip(_index*PageSize).Take(PageSize).ToArray();
        var chosen=page.FirstOrDefault(x => id(x.Draft)==current) ?? page[0];
        foreach (var item in page)
        {
            var data=item.Draft;
            _nav.Add(QueueItem(id(data),title(data),detail(data),item.Status,item==chosen,() =>
            {
                select(id(data));
                ShowSelection();
            }));
        }
        if (pending>0 && (pending>1 || chosen.Status is ReviewStatus.Approved or ReviewStatus.Rejected))
            _nav.Add(Button("下一项待处理",() =>
            {
                int cursor=Array.IndexOf(items,chosen);
                int next=Enumerable.Range(1,items.Length).Select(i => (i+cursor)%items.Length)
                    .First(i => items[i].Status is ReviewStatus.Pending or ReviewStatus.Outdated);
                _filter=0;
                _index=next/PageSize;
                select(id(items[next].Draft));
                Show();
            }));
        return chosen;
    }

    private void Review(bool flow,string id,int revision,ReviewStatus state,string previous,string? problem)
    {
        _aside.Add(Columns("*,auto",Heading("审核决定"),StatusTag(state)));
        if (previous!="") _aside.Add(Box(Stack(4,Label("审核意见",13,Muted),Text(previous)),Paper,11));
        if (problem!=null) _aside.Add(Box(Stack(5,Label("需要处理",14,Caution),Text(problem)),Sand,11,false));
        string noun=flow?"流程":"条款";
        if (state is ReviewStatus.Pending or ReviewStatus.Outdated)
        {
            var key=(flow,id,revision);
            var note=Input(_aside,"审核意见或拒绝原因",_comments.GetValueOrDefault(key,""),74);
            note.Observe(TextBox.TextProperty,e => _comments[key]=e.NewValue);
            void Decide(ReviewStatus decision)
            {
                var next=Store!.Decide(_shown.Revision,flow,id,decision,note.Text);
                _comments.Remove(key);
                Saved(next,noun+State(decision));
            }
            var reject=RejectButton("拒绝"+noun,() => Decide(ReviewStatus.Rejected));
            if (problem==null)
                _aside.Add(Columns("*,*",Button("确认"+noun,() => Decide(ReviewStatus.Approved),true),reject));
            else _aside.Add(reject);
            _aside.Add(Label(flow?"拒绝需填写原因。生成时仅采用已确认流程。":"确认前请对照原件核实摘录与判据。拒绝需填写原因。",13,Muted));
        }
        else
        {
            _aside.Add(Label(state==ReviewStatus.Approved?"编辑后需要重新确认。":"此项已排除，可根据审核意见重新提交。",14,Muted),
                Button("重新打开"+noun,() => Saved(Store!.Decide(_shown.Revision,flow,id,ReviewStatus.Pending,previous),"已重新打开"+noun)));
        }
    }

    private static void ShowFields(Panel panel,DomainField[]? definitions,Dictionary<string,string>? fields)
    {
        foreach (var field in definitions ?? [])
            if (fields?.ContainsKey(field.Key)==true || field.Required)
                panel.Add(Fact(field.Title,fields?.GetValueOrDefault(field.Key) ?? "待补充"));
    }
    private static Func<Dictionary<string,string>?> EditFields(Panel panel,DomainField[]? definitions,Dictionary<string,string>? values)
    {
        var readers=new Dictionary<string,Func<string>>();
        foreach (var field in definitions ?? [])
        {
            string current=values?.GetValueOrDefault(field.Key) ?? "";
            string label=field.Title+(field.Required?"（必填）":"");
            if (field.Choices is { } choices)
            {
                var select=Pick(panel,label,["未指定",..choices],Array.IndexOf(choices,current)+1);
                readers.Add(field.Key,() => select.SelectedIndex<=0?"":choices[select.SelectedIndex-1]);
            }
            else
            {
                var box=Input(panel,label,current);
                readers.Add(field.Key,() => box.Text.Trim());
            }
        }
        return () => readers.Count==0?null:readers.Where(e => e.Value()!="").ToDictionary(e => e.Key,e => e.Value());
    }

    private void SelectRequirement(Reviewed<TestRequirement> item)
    {
        _view=View.Requirements;
        _filter=0;
        _index=Array.IndexOf(_shown.Requirements,item)/PageSize;
        _requirement=item.Draft.Id;
        Show();
    }

    private static string Locator(ClauseRef link) =>
        $"{link.Source}  ·  § {link.Clause}" + (link.Page is { } page ? $"  ·  第 {page} 页" : "");

    private void Requirements()
    {
        var items=_shown.Requirements;
        var item=Queue(items,_requirement,r=>r.Id,r=>r.Title,
            r=>r.RecordOnly?"仅记录":r.Range is { } limit?$"{limit.Low:R} – {limit.High:R} {limit.Unit}":"判据待补充",id => _requirement=id);
        _nav.Add(Divider());
        if (_shown.Sources.Length>0)
            _nav.Add(Button("手工增加条款",() => NewRequirement(_shown.Sources.FirstOrDefault(d => d.Id==_source) ?? _shown.Sources[0])));
        _nav.Add(Button("查看或登记来源",() => Change(View.Sources)));
        if (item==null)
        {
            if (items.Length==0) _body.Add(Title("还没有测试要求","请先登记来源，再通过独立客户端提交条款，或在本机手工录入。"),
                Button("打开 MCP 工具",() => Change(View.Mcp)));
            _aside.Add(Heading("条款提取指引"),Text(_shown.Template.Extract));
            return;
        }
        var r=item.Draft;
        _requirement=r.Id;
        _body.Add(Columns("*,100",Title(r.Title,$"要求 {r.Id}    ·    第 {item.Revision} 版    ·    {Author(item.Author)}"),
            Button("编辑条款",() => EditRequirement(r,false))));
        var limitText=r.RecordOnly?"仅记录":r.Range is { } range?$"{range.Low:R}  至  {range.High:R} {range.Unit}":"待补充数值判据";
        _body.Add(Box(Stack(6,Label("判定条件",13,Accent),Label(limitText,21,Ink),
            Label(r.Range==null?r.Criterion:Basis(r.Range.Basis),13,Body)),Tint,14,false));
        if (r.Missing!="") _body.Add(Box(Label("待补资料    "+r.Missing,14,Caution),Sand,12,false));
        var detail=Stack(12,Fact("适用条件",r.Conditions==""?"未说明":r.Conditions),
            Fact("试验方法",r.Method==""?"需补充":r.Method),Fact("判据",r.Criterion==""?"需补充":r.Criterion));
        ShowFields(detail,_shown.Template.RequirementFields,r.Fields);
        _body.Add(Section("limits","试验要求"),Box(detail),Section("files","条款依据"));
        foreach (var a in r.Sources)
        {
            var doc=_shown.Sources.Single(d => d.Id==a.Source);
            _body.Add(Row("查看来源  "+a.Source,() => { _source=doc.Id; Change(View.Sources); },
                Stack(7,Columns("*,auto",Label($"{doc.Title}  {doc.Edition}    ·    {Locator(a)}",14,Accent),
                    Mark(Symbol.Forward,Muted)),Label(a.Quote,15,Body))));
        }
        _body.Add(Label("摘录由提交者提供，Studio 未读取原件。",13,Muted));
        Review(false,r.Id,item.Revision,item.Status,item.Note,item.Status==ReviewStatus.Outdated
            ? "来源已更新，请对照新版原件编辑并重新保存条款" : WorkflowRules.Problem(() => WorkflowRules.Requirement(_shown,r,true)));
        if (item.Status!=ReviewStatus.Approved) return;
        _aside.Add(Divider(),Heading("从条款创建流程"));
        for (int i=0;i<_shown.Template.Recipes.Length;i++)
        {
            int at=i;
            _aside.Add(Button(_shown.Template.Recipes[i].Title,() => FromRecipe(r,at)));
        }
        _aside.Add(Button("自定义流程",() => NewFlow(r)));
        foreach (var linked in _shown.Flows.Where(f => f.Draft.Requirements.Contains(r.Id)))
            _aside.Add(Button($"查看 {linked.Draft.Id}  {linked.Draft.Title}",() => SelectFlow(linked.Draft.Id)));
    }

    private static string Basis(string basis) => basis switch
    {
        "source"=>"外部摘录（需核对）", "engineer"=>"工程师补充", _=>"候选建议，待核对"
    };

    private void NewRequirement(WorkflowSource source)
    {
        WorkflowStore.RequireGates(_shown,"extract");
        string id=NextId("R",_shown.Requirements.Select(r => r.Draft.Id));
        EditRequirement(new(id,"",[new(source.Id,"","")],"","",""),true);
    }

    private static double? Numeric(TextBox input)
    {
        if (string.IsNullOrWhiteSpace(input.Text)) return null;
        if (double.TryParse(input.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double number) && double.IsFinite(number)) return number;
        throw new InvalidDataException("请输入有效的有限数值，使用小数点。");
    }

    private sealed class CitationList : Panel
    {
        internal void Remove(Control item) => RemoveChild(item);
    }

    private Func<ClauseRef[]> EditCitations(ClauseRef[] initial)
    {
        var list=new CitationList {Spacing=10};
        var readers=new List<Func<ClauseRef>>();
        void Add(ClauseRef link)
        {
            if (readers.Count>=8) throw new InvalidDataException("每条要求最多 8 处引用");
            var first=Stack(6);
            var second=Stack(6);
            var third=Stack(6);
            var source=Pick(first,"引用来源",_shown.Sources.Select(d => $"{d.Id}   {d.Title}").ToArray(),
                Array.FindIndex(_shown.Sources,d => d.Id==link.Source));
            var clause=Input(second,"条款号或定位信息",link.Clause);
            var page=Input(third,"页码（可选）",link.Page?.ToString(CultureInfo.InvariantCulture)??"");
            var row=Stack(8,Columns("1.4*,1.2*,104",first,second,third));
            var quote=Input(row,"原文摘录（请对照原件）",link.Quote,68);
            var card=Box(row,Surface,12,false);
            ClauseRef Read()
            {
                int? pageNumber=null;
                if (!string.IsNullOrWhiteSpace(page.Text))
                {
                    if (!int.TryParse(page.Text,CultureInfo.InvariantCulture,out int number) || number<1)
                        throw new InvalidDataException("请填写正整数页码，无页码时请留空。");
                    pageNumber=number;
                }
                return new(_shown.Sources[source.SelectedIndex].Id,clause.Text.Trim(),quote.Text.Trim().ReplaceLineEndings("\n"),pageNumber);
            }
            if (readers.Count>0)
                row.Add(Columns("*,110",new Border(),RejectButton("移除此引用",() =>
                {
                    readers.Remove(Read);
                    list.Remove(card);
                },editor:true)));
            readers.Add(Read);
            list.Add(card);
        }
        foreach (var link in initial) Add(link);
        _body.Add(Section("files","条款依据"),list,Columns("*,122",
            Label("要求和试验方法可分别引用不同来源。没有页码时请留空。",13,Muted),
            Button("增加引用",() => Add(new(_shown.Sources[0].Id,"","")),editor:true)));
        return () => readers.Select(read=>read()).ToArray();
    }

    private void EditRequirement(TestRequirement r,bool create)
    {
        Editing=true;
        Frame();
        _body.Add(Title((create?"新增":"编辑")+"测试要求",r.Id+"    /    "+_shown.Template.Title));
        var title=Input(_body,"测项标题",r.Title);
        var conditions=Stack(6);
        var methods=Stack(6);
        var condition=Input(conditions,"适用条件",r.Conditions,72);
        var method=Input(methods,"试验方法",r.Method,72);
        _body.Add(Columns("*,*",conditions,methods));
        var criterion=Input(_body,"判据或记录要求",r.Criterion,64);
        var type=Stack(6);
        var limits=Stack(6);
        var mode=Pick(type,"判定方式",["数值范围","仅记录"],r.RecordOnly?1:0);
        var lowPanel=Stack(6);
        var highPanel=Stack(6);
        var unitPanel=Stack(6);
        var low=Input(lowPanel,"下限",r.Range?.Low.ToString("R",CultureInfo.InvariantCulture)??"");
        var high=Input(highPanel,"上限",r.Range?.High.ToString("R",CultureInfo.InvariantCulture)??"");
        var unit=Input(unitPanel,"限值单位",r.Range?.Unit??"");
        string[] bases=["suggestion","source","engineer"];
        var basis=Pick(limits,"数值依据",bases.Select(Basis).ToArray(),Array.IndexOf(bases,r.Range?.Basis??"suggestion"));
        var numeric=Columns("*,*,*",lowPanel,highPanel,unitPanel);
        var recordTip=Label("仅记录会清除数值上下限，生成的记录步骤不作合格判定。",14,Caution);
        void SetMode()
        {
            numeric.Visible=limits.Visible=mode.SelectedIndex==0;
            recordTip.Visible=!numeric.Visible;
        }
        SetMode();
        mode.SelectionChanged+=(_,_) => SetMode();
        _body.Add(Columns("*,*",type,limits),numeric,recordTip);
        var fields=EditFields(_body,_shown.Template.RequirementFields,r.Fields);
        var links=EditCitations(r.Sources);
        var missing=Input(_body,"待补资料（清空后可审核）",r.Missing,62);
        _aside.Add(Heading("核对与保存"),
            Button("保存条款草稿",() =>
            {
                bool recordOnly=mode.SelectedIndex==1;
                var lo=recordOnly?null:Numeric(low);
                var hi=recordOnly?null:Numeric(high);
                if ((lo==null)!=(hi==null) || !recordOnly && (lo==null)!=(unit.Text.Trim()==""))
                    throw new InvalidDataException("数值判定须同时填写上下限和单位，待补充时请将三项留空。");
                var next=r with {Title=title.Text.Trim(),Sources=links(),Conditions=condition.Text,Method=method.Text,
                    Criterion=criterion.Text,Missing=missing.Text.Trim(),RecordOnly=recordOnly,
                    Range=lo==null?null:new(lo.Value,hi!.Value,unit.Text.Trim(),bases[basis.SelectedIndex]),Fields=fields()};
                var saved=Store!.Propose(_shown.Revision,new[] {next},"local");
                _view=View.Requirements;
                _requirement=next.Id;
                _filter=0;
                _index=Array.FindIndex(saved.Requirements,i => i.Draft.Id==next.Id)/PageSize;
                Saved(saved,"请核对并确认条款");
            },true,true),Button("取消编辑",Show,editor:true),
            Label("保存后需重新确认条款，并复核关联流程。判定步骤会带入新的已确认限值。",14,Muted),
            Divider(),Section("guide","引用要求"),Text("请对照原件核实出处、上下限与单位。无法确认的内容请写入待补资料。"),
            Text("选择「外部摘录」时，摘录中需含上下限及单位。推导数值请在判据中写明依据，选「工程师补充」。"));
    }
}
