using Ate.Collaboration;
using Ate.DataFiles;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    internal StudioShare? _share;
    private bool _accepting;
    private bool CanReview => !Busy && _draft == null && _upgrade == null && _csvDraft == null && Name.Text == Project.Name &&
        !RemoteSelected && !Shell.Find<Border>("StationSettings").Visible && !Shell.Find<Border>("RemotePage").Visible;

    private void StopSharing()
    {
        if (_accepting && !ViewClosed) return;
        var previous = _share;
        _share = null;
        previous?.Dispose();
        if (!ViewClosed) Shell.Find<MenuItem>("AgentMenu").Text = "Agent 协作…";
    }

    internal void ShowCollaboration(DataAnalysis? source = null, double from = 0, double to = 0)
    {
        var area = Shell.Find<Border>("Collaboration");
        var page=new CollaborationPage(area,"Agent 协作",StudioUi.Command("返回工作区",()=>area.Visible=false),
            _share,()=>{StopSharing(); ShowCollaboration(source,from,to);});
        var panel=page.Body;
        void Run(Action action)
        {
            try { action(); ShowCollaboration(source,from,to); }
            catch (Exception e) { Status=e.Message; page.Error(e.Message); }
        }
        void Changed() => _dispatcher.TryPost(() =>
        {
            if (ViewClosed) return;
            Shell.Find<MenuItem>("AgentMenu").Text = _share is not { Closed:false } ? "Agent 协作…" :
                _share.Pending != null || _share.JobState == "LOCAL_REVIEW_REQUIRED" ? "Agent 协作 · 待审" : "Agent 协作 · 共享中";
            if (area.Visible) ShowCollaboration(source,from,to);
        });
        void Start(bool edit, bool simulate, bool raw, bool imageOnly=false, DataAnalysis? baseline=null, bool eventsOnly=false,
            bool flow=false,bool evidence=false,bool resources=false)
        {
            if (source == null && !CanReview) throw new InvalidOperationException("请先处理未应用的输入并结束其他任务。");
            if (source == null && simulate && Stations != null)
                throw new InvalidOperationException("试跑仅使用工程内置仿真工位，请先退出自定义工位配置。");
            StopSharing();
            _share = new(_storage, Changed, source == null ? Project : null, edit, simulate,source,raw,from,to,
                imageOnly:imageOnly,baseline:baseline,eventsOnly:eventsOnly,flow:flow,evidence:evidence,resources:resources);
        }
        if (_share is not { Closed:false } session)
        {
            if (source != null)
            {
                page.Context("scope",source.Points.Title,$"选区   {from:G8} 至 {to:G8}   {source.Points.Unit}",null);
                page.Title("signal","共享数据选区","只开放选定区间。单点统计也可能透露读数。");
                page.Choice("history","仅允许读取关联调用的事件","事件类型、等级、状态和判定，不含正文。",
                    () => Run(() => Start(false,false,false,eventsOnly:true)));
                page.Choice("monitor","仅允许趋势图（按样本顺序，无数值标签）","不提供原始点和统计数值。",
                    () => Run(() => Start(false,false,false,true)));
                page.Choice("limits","仅允许区间统计","提供所选区间的统计结果。",
                    () => Run(() => Start(false,false,false)));
                page.Choice("scope","允许区间统计和原始点","包含选区内每个样本的读数。",
                    () => Run(() => Start(false,false,true)));
                if (_baseline is { } baseline && source.Comparable(baseline) && baseline.Points.Range(from,to).First >= 0)
                {
                    page.Title("compare","同时授权两条序列",$"当前 {source.Station.Summary.Station} / {source.Station.Summary.Serial}，基准 {Path.GetFileName(_baseFile)} / {baseline.Station.Summary.Station} / {baseline.Station.Summary.Serial}。");
                    page.Choice("compare","允许双方统计、原始点及配对差值","两条序列均限所选区间。",
                        () => Run(() => Start(false,false,true,baseline:baseline)));
                }
                return;
            }
            page.Context("files",Project.Name,$"{Project.Blocks.Length} 个步骤    ·    当前仿真工程",null);
            page.Side.Add(StudioUi.Rule(), StudioUi.Heading("guide","从标准开始",16),
                StudioUi.Text("新建独立工作流，使用固定地址连接本机客户端。",13,StudioUi.Muted),
                StudioUi.Command("新建并启动 MCP",()=>{area.Visible=false; ShowWorkflows(startMcp:true);},true));
            if (Project.Program is {} program)
            {
                page.Title("scope","测试程序与设备占用","共享资源策略、能力、Studio 授权状态、测试项与步骤编号、角色映射和动作名称。隐藏脚本、参数值和工位连接。");
                page.Choice("inspection","只读资源与占用块","查看占用范围并静态检查，不执行设备操作。",
                    () => Run(() => Start(false,false,false,resources:true)));
                if (program.Environment.Segmented)
                    page.Choice("note","允许设备占用块提案","仅调整本地测试项的占用范围，逐次审阅后应用。",
                        () => Run(() => Start(true,false,false,resources:true)));
                return;
            }
            page.Title("files","工程访问","共享步骤标识、类型、连线、参数、单位和判据。修改与试跑均需本机确认。");
            page.Choice("inspection","只读共享工程结构","查看当前快照，执行静态检查。",
                () => Run(() => Start(false,false,false)));
            page.Choice("note","共享结构并允许提案","可建议修改固定判据或提取单项组件。",
                () => Run(() => Start(true,false,false)));
            page.Choice("play","共享结构、允许提案及申请试跑","逐次批准仿真，仅返回判定。",
                () => Run(() => Start(true,true,false)));
            page.Title("sequence","流程编排与仿真调试","额外共享步骤标题。支持空白或内置工程，步骤须全部启用并使用固定规格。");
            page.Choice("branch","允许编排流程，仅静态检查","增删与移动步骤，连接变量或修改参数。按整组审阅。",
                () => Run(() => Start(true,false,false,flow:true)));
            page.Choice("scope","允许编排、申请试跑并查看试跑明细","包含模拟工位、步骤状态、扫描坐标和读数，不开放历史记录。",
                () => Run(() => Start(true,true,false,flow:true,evidence:true)));
            return;
        }
        page.Context(session.Snapshot==null?"scope":"files",session.Snapshot?.Name??"数据选区",session.GrantLabel,session);
        page.Connect(session,"批准本次本机连接",()=>Run(session.Approve),(label,action)=>StudioUi.Command(label,action));
        if (!session.Approved) return;
        var review = session.ReviewState();
        if (review.Proposal is string id)
        {
            page.Title("inspection","待审提案",id);
            panel.Add(StudioUi.Surface(StudioUi.Text(review.Description),12,StudioUi.Soft),
                StudioUi.Text("应用将创建一个撤销项。切换工程时 Studio 可能自动保存。",13,StudioUi.Muted),
                StudioUi.Columns("*,*",
                StudioUi.Command("应用整组", () => Run(() =>
                {
                    if (!CanReview || !ReferenceEquals(Project,session.Snapshot))
                        throw new InvalidOperationException("工程或编辑状态已变化，无法应用。");
                    _accepting = true;
                    try { session.Decide(id,true,p => Edit(p,p.Blocks.Any(b => b.Id == Selected) ? Selected : p.Blocks.FirstOrDefault()?.Id)); }
                    finally { _accepting = false; }
                    StopSharing();
                }),true),StudioUi.Command("拒绝提案",() => Run(() => session.Decide(id,false,_ => {})))));
        }
        if (review.Job is { } job)
        {
            string target = review.Candidate ? "候选 "+review.TargetProposal : "原工程";
            page.Title("play",$"隔离仿真    工位 {review.Station}    {review.State}",$"作业 {job}    {target}");
            if (review.State == "RUNNING") panel.Add(Row("停止本次仿真",() => Run(() => session.CancelJob(job))));
            if (review.State == "LOCAL_REVIEW_REQUIRED")
                panel.Add(Row(review.Candidate ? "批准一次候选仿真" : "批准一次原工程仿真",() => Run(() =>
                {
                    if (!CanReview || Stations != null || !ReferenceEquals(Project,session.Snapshot)) throw new InvalidOperationException("工程、工位或编辑状态已变化。");
                    session.DecideJob(job,true);
                })), Row("拒绝试跑",() => Run(() => session.DecideJob(job,false))));
        }
    }
}
