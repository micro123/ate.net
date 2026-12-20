using Ate.Collaboration;
using Ate.Workflows;
using SimpleSharp.Gui.Controls;

namespace Ate;

internal sealed partial class WorkflowWorkspace
{
    private void StopShare()
    {
        var session=Share;
        Share=null;
        session?.Dispose();
    }

    private bool _advancedConnection;
    private void StartDevelopment() => StartShare(true,true,development:true);

    private void StartShare(bool proposals,bool requirements,bool development=false)
    {
        StopShare();
        StudioShare? started=null;
        void Changed() => dispatcher.TryPost(() =>
        {
            if (_closed || started==null || started!=Share) return;
            if (_view==View.Mcp && !Editing) Show();
            else
            {
                RefreshMcpLink();
                if (started.Closed || _shown.Revision!=Store?.Current.Revision || started.Pending!=null)
                    Message(started.Closed ? started.Http?.Error??"MCP 已停止" : "MCP 有更新，请刷新本页或打开 MCP。");
            }
        });
        try
        {
            started=Share=new StudioShare(storage,Changed,workflow:Store!,propose:proposals,allowRequirements:requirements);
            if (development) started.StartHttp(StudioLink.DefaultHttpPort,development:true);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StopShare();
            Change(View.Mcp);
            Message(e.Message,true);
            return;
        }
        Change(View.Mcp);
    }

    // In stdio mode the independent client starts its own process.
    internal static (string Command,string Config,bool Located) Connection(string directory,Guid instance)
    {
        string name=OperatingSystem.IsWindows()?"Ate.Studio.Mcp.exe":"Ate.Studio.Mcp";
        string? file=StudioHttp.Locate(directory,"Ate.Studio.Mcp");
        string command=file??name;
        string[] args=["--instance",instance.ToString("N"),"--wait-for-approval"];
        string config=WorkflowJson.Describe(new {mcpServers=new Dictionary<string,object>{{"ate-workflow",new {command,args}}}});
        if (command.Contains(' ')) command=OperatingSystem.IsWindows() ? $"& \"{command}\"" : $"\"{command}\"";
        return (command+" "+string.Join(' ',args),config,file!=null);
    }

    private void Mcp()
    {
        _nav.Add(Section("station","本机协作"),Label(_shown.Name,17),Label($"{_shown.Template.Title}  ·  r{_shown.Revision}",13,Muted),
            Divider(),Fact("来源",_shown.Sources.Length.ToString()),Fact("测试要求",_shown.Requirements.Length.ToString()),
            Fact("测试流程",_shown.Flows.Length.ToString()));
        _aside.Add(Section("guide","协作范围"),
            Text("仅共享当前工作流。客户端可见标准来源、条款摘录、模板、流程和审核意见。"),
            Text("原件交给客户端读取。客户端可能将内容发送给外部模型。"),
            Divider(),Label("由你审核",16),Text("确认条款和流程、接受预览、打开或导出工程都在 Studio 完成。客户端不能运行工程或操作仪器。"));
        if (Share is not {Closed:false} session)
        {
            _nav.Add(Divider(),Badge("未启动",Muted,Line));
            if (Share?.Http?.Error is string failure) _body.Add(Box(Label(failure,14,Negative),Rose));
            _body.Add(Title("本机 MCP","开发模式    ·    Streamable HTTP"),
                Box(Stack(10,Label(StudioLink.DevelopmentUrl,17,Accent),
                    Text("手动启动后，本机客户端无需令牌即可登记来源、提交条款和流程、申请生成预览。"),
                    Button("启动本机 MCP",StartDevelopment,true)),Selection),
                Button(_advancedConnection?"收起高级连接":"高级连接 · 指定权限或使用 stdio",() =>
                { _advancedConnection=!_advancedConnection; Show(); }));
            if (!_advancedConnection) return;
            _body.Add(Section("limits","选择权限"),Text("选定后可用带令牌的 HTTP 或 stdio。连接须批准，15 分钟后到期。"));
            void Option(string title,string detail,bool flows,bool requirements)
            {
                _body.Add(Row(title,() => StartShare(flows,requirements),Columns("*,20",
                    Stack(6,Label(title,16,Accent),Label(detail,14,Body)),Mark(Symbol.Forward,Accent))));
            }
            Option("只读核对","查看条款、流程、覆盖情况和审核意见。不能提交草稿或申请生成。",false,false);
            Option("允许提交流程","从已确认的条款开始，可使用配方、编排流程并申请生成预览。",true,false);
            Option("允许登记来源、提交条款与流程","适合从空白工作流开始。同时允许申请预览，仍需逐项在本机审核。",true,true);
            _body.Add(Section("sequence","预定工作流"),Text("用 ate_workflow_guide 获取路径和退回分支，用 ate_workflow_task 查询进度和下一步。"),
                Label("标准到工程    ·    已审条款编排    ·    按意见修订    ·    只读覆盖检查",14,Muted));
            foreach (var route in _shown.Template.Routes??[])
                _body.Add(Label($"领域路径    {route.Title}    ·    {route.Id}",14,Accent));
            return;
        }
        bool development=session.Http is {Development:true};
        string rights=session.AllowsRequirements?"来源、条款、流程与预览":session.AllowsDrafts?"流程与预览":"只读核对";
        _nav.Add(Divider(),Badge(session.Approved?"已连接":session.Connected?"待批准":session.Http is {Url:null}?"正在启动":"等待客户端",session.Approved?Positive:Caution,
            session.Approved?Mint:Sand),
            RejectButton(development?"停止 MCP":"停止工作流共享",() => { StopShare(); Show(); }),
            Label(rights,14),Label(session.Expiry is { } until ? $"有效至 {until.ToLocalTime():HH:mm:ss}" : "退出当前工作流时自动关闭",13,Muted));
        Button Action(string title,Action call) => Button(title,call);
        if (development)
        {
            _body.Add(Title(session.Http!.Url==null?"正在启动本机 MCP":session.Approved?"客户端已连接":"本机 MCP 已就绪",
                    "本机开发模式    ·    Streamable HTTP    ·    无需令牌"),
                Box(McpConnection.Http(session,Action),Selection));
            if (session.Http.Url==null) return;
            if (!session.Approved)
            {
                _body.Add(Section("flow","连接 Agent"),
                    Text("首次使用时，将地址填入客户端，或复制 Codex 配置。以后启动时，刷新客户端的工具列表即可。"),
                    Text("连接后把标准文档交给 Agent，让它登记来源并提交条款草稿。"));
                return;
            }
            if (_shown.Sources.Length==0)
            {
                _body.Add(Section("files","把标准文档交给 Agent"),
                    Text("请在客户端附上原件，告诉 Agent 需要分析的章节。它会登记来源并提交条款草稿，你可以在这里审核。"),
                    Button("手工登记来源",() => EditSource(null)));
                return;
            }
        }
        else if (!session.Approved)
        {
            _body.Add(Title("授权独立客户端","仅在你启动了预期的本机客户端后批准连接。"));
            if (session.Connected)
                _body.Add(Button("批准工作流连接",() => {session.Approve(); Show();},true));
            if (session.Http!=null || !session.Connected)
            {
                _body.Add(Box(Stack(10,Section("station","本机 HTTP    ·    由 Studio 启动"),
                    McpConnection.Http(session,Action)),Selection));
                if (session.Http!=null)
                {
                    _body.Add(Label("首次列举工具会等待批准，最长 30 秒。若列表为空，请批准后在客户端刷新。",14,Muted));
                    return;
                }
            }
            var launch=Connection(AppContext.BaseDirectory,session.Instance);
            var cmd=new McpConnection.CopyBox {Text=launch.Command,IsReadOnly=true,Height=38,AccessibleName="MCP 连接命令"};
            void Copy(string value,string what)
            {
                if (!cmd.Copy(value)) throw new InvalidOperationException("无法写入剪贴板。可在文本框中手工复制。");
                Message("已复制"+what);
            }
            _body.Add(Section("station","stdio    ·    由客户端启动"),cmd,
                Columns("*,*",Button("复制启动命令",() => Copy(launch.Command,"启动命令")),
                    Button("复制 MCP 配置",() => Copy(launch.Config,"客户端配置"))),
                Label(launch.Located?"已找到配套适配器。复制配置后请合并到客户端的 mcpServers。":
                    "未找到相邻的适配器。请把配置中的 command 换成本机适配器路径，或将适配器加入 PATH。",14,Body),
                Label("启动参数 --wait-for-approval 让首次工具发现最多等待 30 秒。请及时批准，并在客户端刷新工具列表。",14,Muted),
                Label("连接断开后需重新共享，并使用新的实例号。",14,Muted));
            return;
        }
        else
        {
            _body.Add(Title(session.Http==null?"客户端已连接":"已授权本机 HTTP","外部提交的草稿会保存在本机，可随时进入对应页面审核。"));
            if (session.Http?.Url is string url) _nav.Add(Label(url,13,Accent));
        }
        if (session.PendingGeneration(_shown.Revision) is (var op,var candidate))
        {
            var request=Stack(8,Label("待审生成申请",17,Accent),
                Label($"修订 {candidate.Revision}    ·    {candidate.Outputs.Length} 个工程    ·    {op}",14,Body));
            foreach (var one in candidate.Outputs)
            {
                var group=Stack(0,Columns("22,*,auto",Ate.Controls.DesktopIcons.Create("files",18),
                    Label(one.Project.Name,15),Badge($"{one.Mapping.Length} 条流程",Muted,Surface)));
                for (int i=0;i<one.Mapping.Length;i++)
                {
                    var flow=_shown.Flows.Single(f=>f.Draft.Id==one.Mapping[i].Id);
                    group.Add(FlowBranch(flow.Draft,flow.Status,i==one.Mapping.Length-1));
                }
                request.Add(Box(group,Paper,10,false));
            }
            request.Add(Columns("*,*",Button("接受并查看生成预览",() =>
            {
                _preview=session.DecideGeneration(op,true);
                _layout=candidate.Layout;
                Change(View.Output);
            },true),RejectButton("拒绝生成申请",() => { session.DecideGeneration(op,false); Show(); })));
            _body.Add(Box(request,Selection));
        }
        _body.Add(Section("check","待处理工作"),
            Columns("*,*",Summary("已确认条款",_shown.Requirements.Count(r=>r.Status==ReviewStatus.Approved),_shown.Requirements.Length,"核对原文和方法"),
                Summary("已确认流程",_shown.Flows.Count(r=>r.Status==ReviewStatus.Approved),_shown.Flows.Length,"核对步骤和判据")),
            Columns("*,*",Button("查看条款草稿",() => Change(View.Requirements)),Button("查看流程草稿",() => Change(View.Flows))),
            Label("停止共享会撤销未处理的生成申请。已保存的条款、流程与审核进度仍可继续使用。",14,Muted));
    }

    private bool _gapsOnly;
    private int _projectPage;

    private Button FlowBranch(TestFlow flow,ReviewStatus status,bool last)
    {
        var title=Label($"{flow.Id}    {flow.Title}",14,Body);
        title.Margin=new(0,10);
        var face=Columns("24,*,auto,16",new StudioUi.Branch(last),title,StatusTag(status),Mark(Symbol.Forward,Muted,14));
        var row=Row($"查看流程 {flow.Id}  {flow.Title}",() => SelectFlow(flow.Id),face,flat:true);
        row.Padding=new(10,0);
        row.AccessibleName+=$"，{State(status)}";
        return row;
    }

    private void Output()
    {
        var flows=_shown.Flows;
        var approved=flows.Where(f => f.Status==ReviewStatus.Approved).ToArray();
        var linked=approved.SelectMany(f => f.Draft.Requirements).ToHashSet();
        int accepted=_shown.Requirements.Count(r => r.Status==ReviewStatus.Approved);
        int rejected=flows.Count(f => f.Status==ReviewStatus.Rejected);
        int remaining=flows.Length-approved.Length-rejected;
        _nav.Add(Section("report","覆盖概览"),
            Summary("要求已覆盖",linked.Count,accepted,accepted==0?"尚无已确认要求":accepted==linked.Count?"已全部覆盖":$"未覆盖 {accepted-linked.Count} 条要求"),
            Summary("流程已确认",approved.Length,flows.Length,$"待处理 {remaining}    已拒绝 {rejected}"),
            Label("只有已确认的流程计入覆盖。覆盖不代表实物检测合格。",13,Muted),
            Divider(),Button("返回流程审核",() => Change(View.Flows)),Button("核对测试要求",() => Change(View.Requirements)));
        _aside.Add(Section("publish","生成工程"));
        string[] modes=["合并为一个工程","每条流程独立生成","按工程分组生成"];
        var pick=Pick(_aside,"组织方式",modes,(int)_layout);
        pick.SelectionChanged+=(_,_) =>
        {
            if (pick.SelectedIndex<0 || pick.SelectedIndex==(int)_layout) return;
            _layout=(ProjectLayout)pick.SelectedIndex;
            _preview=null;
            _projectPage=0;
            Show();
        };
        _aside.Add(Label(_layout switch
        {
            ProjectLayout.Combined=>"将确认的流程依次放入同一个仿真工程，共享工位状态。",
            ProjectLayout.Separate=>"每条确认流程生成一个独立工程。",
            _=>"同组流程合并。请先为每条确认流程填写工程分组。"
        },13,Muted));
        var gate=WorkflowStore.NextGate(_shown,"generate");
        if (_preview==null && gate!=null && approved.Length>0)
            _aside.Add(Box(Label("请先完成本机复核    "+gate.Title,14,Caution),Sand,10,false));
        else if (_preview==null)
            _aside.Add(Button("检查并生成预览",() =>
            {
                _projectPage=0;
                _preview=Store!.AtRevision(_shown.Revision,b => WorkflowCompiler.Generate(b,_layout));
                Show();
            },true));
        _aside.Add(Label(_shown.Template.RequireCoverage?"需处理全部草稿并覆盖所有确认要求。":"可以仅生成已确认的部分。",13,Muted));
        if (_preview==null && _shown.Generation is { } decision)
        {
            _aside.Add(Text(decision.Accepted?"上次生成预览已接受":"上次生成申请已拒绝"));
            if (decision.Accepted)
                _aside.Add(Button("恢复已接受的预览",() =>
                {
                    _preview=Store!.AtRevision(_shown.Revision,WorkflowStore.ResumePreview);
                    _layout=decision.Layout;
                    _projectPage=0;
                    Show();
                }));
        }
        if (_preview is { } preview)
        {
            _aside.Add(Divider(),Section("save","导出工程集"),
                Label($"本次导出 {preview.Outputs.Length} 个工程，包含 {approved.Length} 条流程。",14,Body),
                Button("导出全部工程与索引…",() =>
                {
                    if (desk.ChooseWorkflowExport?.Invoke(false,"workflow-r"+preview.Revision) is not { } path) return;
                    Store!.AtRevision(preview.Revision,b => { WorkflowCompiler.Export(b,preview,path); return true; });
                    Message("已导出 "+preview.Outputs.Length+" 个工程与追溯索引");
                },true),Label("ZIP 内含 .atevis 和 trace.json。索引包含来源信息、条款号、限值和步骤映射，不含摘录和审核意见。",13,Muted));
            _body.Add(Columns("*,auto",Title("仿真工程预览",$"{modes[(int)preview.Layout]}   ·   {preview.Outputs.Length} 个工程   ·   修订 {preview.Revision}"),
                Badge("静态检查通过",Positive,Mint)));
            const int pageSize=5;
            if (preview.Outputs.Length>pageSize)
            {
                int pages=(preview.Outputs.Length+pageSize-1)/pageSize;
                _projectPage=Math.Clamp(_projectPage,0,pages-1);
                var previous=Button("前一组",() => { _projectPage--; Show(); });
                var next=Button("后一组",() => { _projectPage++; Show(); });
                previous.IsEnabled=_projectPage>0;
                next.IsEnabled=_projectPage+1<pages;
                _body.Add(Columns("*,86,86",Text($"第 {_projectPage+1} / {pages} 组"),previous,next));
            }
            else _projectPage=0;
            foreach (var output in preview.Outputs.Skip(_projectPage*pageSize).Take(pageSize))
            {
                var button=Button("打开为新工程",() =>
                {
                    var project=Store!.AtRevision(preview.Revision,_ => output.Project);
                    open(project);
                });
                button.ToolTipText="作为未保存的仿真工程打开 "+output.Project.Name;
                var content=Stack(8,Columns("*,118",Stack(4,Label(output.Project.Name,17,Accent),
                    Label($"{output.Mapping.Length} 条流程   ·   {output.Project.Blocks.Length} 个节点",13,Muted)),button));
                foreach (var map in output.Mapping)
                {
                    var f=approved.Single(item => item.Draft.Id==map.Id);
                    var mappedRequirements=string.Join("、",map.Requirements);
                    var target=Stack(3,Label($"{map.Id}    {f.Draft.Title}    v{map.Revision}",14,Ink),
                        Label("工程节点    "+map.GroupNode,13,Muted));
                    var trace=Columns("0.55*,26,*,16",Label("要求    "+mappedRequirements,14,Accent),
                        new StudioUi.Wire(),target,Mark(Symbol.Forward,Muted,14));
                    content.Add(Row($"查看流程 {map.Id}，要求 {mappedRequirements}，工程节点 {map.GroupNode}",
                        ()=>SelectFlow(map.Id),trace,flat:true));
                }
                _body.Add(Box(content,Selection));
            }
        }
        else
        {
            _body.Add(Title("生成前检查",$"将纳入 {approved.Length} 条流程，排除 {remaining} 条待处理和 {rejected} 条已拒绝流程。"));
            if (approved.Length==0)
                _body.Add(Box(Label("尚无已确认流程。请先审核流程，再生成预览。",14,Caution),Sand,12,false));
        }
        _body.Add(Columns("*,140",Section("limits","要求与流程"),
            Button(_gapsOnly?"显示全部要求":"仅看未覆盖",() => { _gapsOnly=!_gapsOnly; _index=0; Show(); })));
        var requirements=_shown.Requirements.Where(r=>!_gapsOnly ||
            r.Status==ReviewStatus.Approved && !linked.Contains(r.Draft.Id)).ToArray();
        if (requirements.Length==0) _body.Add(Text(_gapsOnly?"没有未覆盖的已确认要求。":"尚未提交测试要求。"));
        Pager(_body,requirements.Length,PageSize);
        foreach (var r in requirements.Skip(_index*PageSize).Take(PageSize))
        {
            var id=r.Draft.Id;
            var status=r.Status!=ReviewStatus.Approved ? StatusTag(r.Status) :
                linked.Contains(id)?Badge("已覆盖",Positive,Mint):Badge("未覆盖",Caution,Sand);
            var item=Stack(0,Row($"查看要求 {id}  {r.Draft.Title}",() => SelectRequirement(r),
                Columns("*,auto,16",Stack(4,Label($"{id}   {r.Draft.Title}",16),
                    Label(string.Join("    ",r.Draft.Sources.Select(Locator)),13,Muted)),status,Mark(Symbol.Forward,Muted,14)),flat:true));
            var related=flows.Where(f=>f.Draft.Requirements.Contains(id)).ToArray();
            for (int i=0;i<related.Length;i++)
                item.Add(FlowBranch(related[i].Draft,related[i].Status,i==related.Length-1));
            _body.Add(RowCard(item));
        }
    }
}
