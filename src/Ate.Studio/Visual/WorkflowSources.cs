using Ate.Workflows;
using SimpleSharp.Gui.Controls;

namespace Ate;

internal sealed partial class WorkflowWorkspace
{
    private void Sources()
    {
        Control ConnectionButtons()
        {
            if (Share is {Closed:false}) return Button("查看 MCP 连接",() => Change(View.Mcp),true);
            return Stack(7,Button("启动本机 MCP",StartDevelopment,true),
                Button("高级连接",() => { _advancedConnection=true; Change(View.Mcp); }));
        }
        _nav.Add(Section("files","标准来源"),Label($"已登记 {_shown.Sources.Length} / 16",13,Muted));
        var doc=_shown.Sources.FirstOrDefault(d => d.Id==_source) ?? _shown.Sources.FirstOrDefault();
        foreach (var d in _shown.Sources)
            _nav.Add(Row($"{d.Id}  {d.Title}",() => { _source=d.Id; _index=0; ShowSelection(); },
                Stack(5,Label($"{d.Id}   {d.Edition}",13,Muted),Label(d.Title,15,doc==d?Accent:Ink)),d==doc));
        if (doc!=null) _nav.Add(Button("手工登记来源",() => EditSource(null)));
        _aside.Add(Section("guide","条款提取指引"),Text(_shown.Template.Extract),Divider(),
            Label("原件由你或独立客户端保管。请对照原件核对版本、摘录、方法和数值。",14,Muted));
        if (doc==null)
        {
            _body.Add(Title("登记第一份标准来源","选择一种方式开始。多份标准、试验方法或规格书可同时作为依据。"),
                Box(Stack(10,Section("flow","交给 Agent 处理"),
                    Text("客户端读取原件并提交草稿，你在 Studio 逐条审核。本机开发模式使用固定端口 7463，无需令牌。"),
                    ConnectionButtons())),
                Box(Stack(10,Section("limits","手工录入"),Text("先登记标准编号或名称，再逐条填写测试要求、定位信息和必要摘录。"),
                    Button("手工登记来源",() => EditSource(null)))));
            return;
        }
        _source=doc.Id;
        _body.Add(Columns("*,134",Title(doc.Title,$"来源 {doc.Id}    ·    版本 {(doc.Edition==""?"未提供":doc.Edition)}"),
            Button("修改来源或换版",() => EditSource(doc))));
        if (doc.Sha256!=null) _body.Add(Box(Stack(5,Label("外部提供的 SHA-256，未在 Studio 核验",13,Muted),Text(doc.Sha256))));
        var linked=_shown.Requirements.Where(r => r.Draft.Sources.Any(a => a.Source==doc.Id)).ToArray();
        _body.Add(Columns("*,118",Section("limits",$"关联要求  ·  {linked.Length}"),Button("手工增加条款",() => NewRequirement(doc))));
        if (linked.Length==0) _body.Add(Text("此来源尚未关联要求。可手工补充，或等待独立客户端提交。"));
        Pager(_body,linked.Length,PageSize);
        foreach (var r in linked.Skip(_index*PageSize).Take(PageSize))
            _body.Add(Row($"{State(r.Status)}    {r.Draft.Id}    {r.Draft.Title}",() => SelectRequirement(r),
                Columns("*,auto,16",Stack(5,Label($"{r.Draft.Id}   {r.Draft.Title}",16),
                    Label(string.Join("    ",r.Draft.Sources.Where(a => a.Source==doc.Id).Select(Locator)),13,Muted)),
                    StatusTag(r.Status),Mark(Symbol.Forward,Muted,14))));
        _aside.Add(Button("查看测试要求",() => Change(View.Requirements),true),
            ConnectionButtons(),Divider(),
            Label("手工登记或换版会结束当前共享。更改来源后，关联要求和流程需重新复核。",13,Muted));
    }

    private void EditSource(WorkflowSource? previous)
    {
        Editing=true;
        Frame();
        _body.Add(Heading(previous==null?"登记标准来源":"修改来源或换版"));
        var id=Input(_body,"来源编号",previous?.Id ?? NextId("D",_shown.Sources.Select(d => d.Id)));
        id.IsReadOnly=previous!=null;
        var title=Input(_body,"标准编号或名称",previous?.Title ?? "");
        var edition=Input(_body,"版本（可选）",previous?.Edition ?? "");
        var hash=Input(_body,"原件 SHA-256（可选）",previous?.Sha256 ?? "");
        _body.Add(Text("只填写来源信息，请勿填写文件路径或原件全文。原件及其摘要由提供方保管与核实。"));
        if (previous!=null)
        {
            int count=_shown.Requirements.Count(r => r.Status!=ReviewStatus.Rejected && r.Draft.Sources.Any(a => a.Source==previous.Id));
            _aside.Add(Text($"本次更改将使 {count} 条要求及其关联流程需要复核。请对照新版原件重新提交引用。",true));
        }
        _aside.Add(Button(previous==null?"保存来源":"确认换版并重新复核",() =>
        {
            var doc=new WorkflowSource(id.Text.Trim(),title.Text.Trim(),edition.Text.Trim(),
                string.IsNullOrWhiteSpace(hash.Text)?null:hash.Text.Trim());
            WorkflowRules.Source(doc);
            StopShare();
            var next=previous==null ? Store!.Register(_shown.Revision,[doc],"local") : Store!.ReplaceSource(_shown.Revision,doc);
            _source=doc.Id;
            _index=0;
            Saved(next,previous==null?"已登记来源":"来源已更新，请复核关联要求");
        },true,true),Button("取消编辑",Show,editor:true));
    }

    private void History()
    {
        _nav.Add(Section("history","工作流记录"),Summary("附加环节",_shown.SignedGates.Length,_shown.Template.Gates?.Length??0,"已完成的本机复核"),
            Button("查看覆盖与生成",() => Change(View.Output)));
        _body.Add(Title("审核记录",$"共 {_shown.History.Length} 项    ·    最新记录在前    ·    本机时间"));
        Pager(_body,_shown.History.Length,12);
        foreach (var e in _shown.History.Reverse().Skip(_index*12).Take(12))
        {
            string action=e.Action switch
            {
                "create"=>"新建工作流","register-sources"=>"登记来源","replace-source"=>"更新来源","sign"=>"完成复核",
                "requirements"=>"提交条款","flows"=>"提交流程","accept-preview"=>"接受预览","reject-preview"=>"拒绝预览",
                "flow-Approved"=>"确认流程","flow-Rejected"=>"拒绝流程","flow-Pending"=>"重新打开流程",
                "requirement-Approved"=>"确认条款","requirement-Rejected"=>"拒绝条款","requirement-Pending"=>"重新打开条款",
                _=>e.Action
            };
            var row=Stack(5,Columns("*,auto",Label($"{action}    {e.Item}",15),Badge($"r{e.Revision}",Accent,Tint)),
                Label($"{e.At.ToLocalTime():yyyy-MM-dd HH:mm:ss}    ·    {Author(e.Actor)}    ·    摘要 {e.Digest[..Math.Min(12,e.Digest.Length)]}",13,Muted));
            if (e.Note!="") row.Add(Text(e.Note));
            _body.Add(Box(row));
        }
        _aside.Add(Heading("领域模板"),Text(_shown.Template.Title),Text(_shown.Template.Extract),Text(_shown.Template.Design),
            Text($"已复核 {_shown.SignedGates.Length} / {_shown.Template.Gates?.Length ?? 0} 个附加环节"));
        foreach (var g in _shown.Template.Gates ?? [])
            _aside.Add(Text((_shown.SignedGates.Contains(g.Id)?"已完成  ":"待复核  ")+g.Title));
    }
}
