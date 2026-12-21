using Ate.Collaboration;
using Ate.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Views;

internal sealed partial class DriverWorkspace
{
    private readonly Border _review = new() { Visible=false,BackgroundColor=Color.White };
    private StudioShare? _session;
    private DriverDraft? _beforeProposal, _afterProposal;
    private string _priorWatches = "";
    private int[] _priorPoints = [];
    private bool _applyingEdit;

    private void InvalidateShare()
    {
        if (_loading || _applyingEdit || _session == null) return;
        StopSharing();
        Status("草稿已变化，旧提案和试跑授权已失效。");
    }

    internal void StopSharing()
    {
        var previous = _session;
        _session = null;
        previous?.Dispose();
        _review.Visible = false;
    }

    private void Review()
    {
        var page = new CollaborationPage(_review,"驱动协作",
            StudioUi.Command("返回驱动编辑器",()=>_review.Visible=false),_session,StopSharing);
        var panel = page.Body;
        void Run(Action run)
        {
            try { run(); }
            catch (Exception e) { page.Error(e.Message); }
        }
        Button Action(string label,Action run) => StudioUi.Command(label,()=>Run(run));
        if (_session is not { Closed:false } session)
        {
            page.Context("scripts", Selected.Method.Name,_signature.Text,null);
            if (_beforeProposal != null)
                panel.Add(Action("撤销上次应用并恢复原草稿",() =>
                {
                    if (Snapshot() != _afterProposal) throw new InvalidOperationException("当前草稿已变化，不能覆盖。");
                    Load(_beforeProposal);
                    _watches.Text = _priorWatches;
                    _points.UnionWith(_priorPoints);
                    _beforeProposal = _afterProposal = null;
                    Refresh();
                    _review.Visible=false;
                }));
            void Start(bool shareMethod)
            {
                if (Busy) throw new InvalidOperationException("请先结束当前调试。");
                var draft = Snapshot();
                _session = new StudioShare(_storage,() => _dispatcher.TryPost(() =>
                {
                    if (_review.Visible) Review();
                    else if (_session is { Closed:false }) Status("驱动协作有更新，请打开协作面板复核。");
                }),driver:new DriverEdit(draft,draft.Method,shareMethod));
                Review();
            }
            page.Title("scripts","共享当前方法","万用表和非标准行协议设备可申请虚拟 UART 探测，每次须单独批准。");
            page.Choice("new","允许提案补齐    "+Selected.Method.Name,
                "共享方法签名和服务说明，保留现有实现。",()=>Run(()=>Start(false)));
            page.Choice("compare","共享并允许替换    "+Selected.Method.Name,
                "共享所选方法的完整源码，包括方法内注释和常量。请在批准连接前核对源码。",()=>Run(()=>Start(true)));
            page.Title("inspection","服务说明");
            panel.Add(StudioUi.Text(_services.Text,14,StudioUi.Muted));
            if (_domain.Definition is { } spec)
                panel.Add(StudioUi.Text($"将共享所选动作的命令映射    {LineDefinition.Parse(spec).Method(Selected.Method.Name).Command}"));
            return;
        }
        var edit = session.Driver!;
        void Current()
        {
            if (Busy || Snapshot() != edit.Draft) throw new InvalidOperationException("设备接口、参数或草稿已改变，请停止共享。");
        }
        page.Context("scripts", edit.ShareMethod?"替换方法":"补齐方法",edit.Signature,session);
        if (edit.Original is { } original)
        {
            page.Title("scripts","共享的原方法");
            panel.Add(StudioUi.Surface(new ScrollViewer {Height=164,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                Content=new ScriptEditor {Text=original,IsReadOnly=true,AccessibleName="共享的原方法"}},0));
        }
        page.Connect(session,"批准这次连接",()=>Run(()=>{Current();session.Approve();}),Action);
        if (!session.Approved) return;
        var review = session.ReviewState();
        if (review.Proposal is string id)
        {
            page.Title("inspection",edit.ShareMethod ? "替换所选方法" : "新增方法","其他方法保持原样。");
            panel.Add(StudioUi.Surface(StudioUi.Text(review.Description),12,StudioUi.Soft),
                Action(edit.ShareMethod ? "应用方法替换" : "应用新增方法",() =>
                {
                    Current();
                    if (session.JobState is "RUNNING" or "STOPPING") throw new InvalidOperationException("请等待退出探测。");
                    session.DecideDriver(id,true,next =>
                    {
                        _beforeProposal = edit.Draft;
                        _priorPoints = [.._points];
                        _priorWatches = _watches.Text;
                        _applyingEdit = true;
                        try { _editor.Text = next.Source; }
                        finally { _applyingEdit = false; }
                        _points.Clear();
                        _afterProposal = Snapshot();
                        Refresh();
                    });
                    StopSharing();
                }),Action("拒绝提案",() => session.DecideDriver(id,false,_ => {})));
        }
        if (review.Job is { } job)
        {
            page.Title("instrument","虚拟 UART 探测",review.Probe+"    "+review.State);
            if (review.State == "RUNNING") panel.Add(Action("停止本次探测",() => session.CancelJob(job)));
            if (review.State == "LOCAL_REVIEW_REQUIRED")
                panel.Add(Action("批准一次候选探测",() => { Current(); session.DecideJob(job,true); }),
                    Action("拒绝探测",() => session.DecideJob(job,false)));
        }
    }
}
