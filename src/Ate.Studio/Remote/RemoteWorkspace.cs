using System.Net.Sockets;
using Ate.Controls;
using Ate.Remote;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;
using Button = SimpleSharp.Gui.Controls.Button;

namespace Ate.Views;

public sealed partial class RemoteWorkspace : ContainerControl
{
    private readonly VisualDesk _desk;
    private readonly IUiDispatcher _dispatcher;
    private readonly string _folder;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _work;
    private bool _reading;
    private bool _binding;
    private int _page;
    private bool _closed;
    private TargetConnection? _link;
    private RemoteClient? Client => _link?.Client;
    private Snapshot? _state;
    private Guid _subscription;
    private readonly Button[] _tabs;
    private readonly Grid[] _pages;

    internal bool SelectedTarget { get; private set; }
    internal bool Online => Client?.Connected == true;
    internal bool Working => _work != null;
    internal bool Stale => SelectedTarget && !Online;
    internal string NameOfTarget => string.IsNullOrWhiteSpace(AliasInput.Text) ? HostInput.Text : AliasInput.Text;
    internal string Label => !SelectedTarget ? "目标" : Stale ? "失联" : "远程";
    internal string? Station => _attempt?.Station ?? _station;
    internal string[] Stations => _plan?.StationIds ?? _state?.StationIds ?? [];
    internal Snapshot? View => _state;
    internal RemoteClient? Connection => Client;
    internal bool Locked => _attempt != null;
    internal bool Debugging => _attempt?.Station != null;
    internal bool CanSignal => Online && Debugging && _lease != null && _debug != null && !Ending(_debug) &&
        !_debug.Lost && _debug.Phase is not ("stopping" or "archiving");
    internal bool Paused => CanSignal && _debug?.Pause != null;
    internal bool CanStart => Online && !_resync && !Working && !Locked && !Approval.Visible && _state?.CanAcquire == true &&
        _plan is { DebugRestriction:null } plan && plan.StationProfileHash == _state.StationProfileHash &&
        plan.DebugStations.Contains(_station) && _candidate?.PackageId == plan.PackageId &&
        _desk.Matches(_candidate) && Client!.Welcome.DynamicStations && Client.Welcome.Controls.Contains("StartDebug");

    internal RemoteWorkspace(VisualDesk desk, IUiDispatcher dispatcher, string folder)
    {
        (_desk,_dispatcher,_folder) = (desk,dispatcher,folder);
        InitializeLayout();
        _tabs = [ConnectTab, ProgramTab, ObserveTab, ResultsTab];
        _pages = [Network, Delivery, ObservePage, ResultsPage];
        foreach (var (button, icon) in new (Button, string)[] {
            (ConnectTab,"remote"), (ProgramTab,"publish"), (ObserveTab,"monitor"), (ResultsTab,"history"),
            (BackKey,"designer"), (LocalKey,"home"), (ConnectKey,"remote"), (BuildKey,"check"), (FileKey,"open"),
            (SendKey,"publish"), (DebugKey,"play"), (ReloadKey,"retry"), (ReadKey,"report"), (WaveKey,"scope") })
            DesktopIcons.Attach(button,icon,16);
        InitNetwork();
        InitDelivery();
        InitMonitoring();
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));

    internal void Open()
    {
        Page(!Online || Locked && _lease == null ? 0 : Debugging ? 2 : 1);
        if (!SelectedTarget) Say("请选择 Runner 并连接。现场测试期间可下载候选包和查看现场读数。");
        else if (Stale) Say("数据已过期，请连接原 Runner 并查询原任务。",true);
    }

    private void Page(int page)
    {
        if (Approval.Visible) return;
        _page = page;
        for (int i = 0; i < _tabs.Length; i++)
        {
            _tabs[i].NormalColor = Color.FromRgb(page == i ? 0x075FABu : 0xFFFFFFu);
            _tabs[i].Foreground = page == i ? Color.White : Color.FromRgb(0x152B3E);
            _tabs[i].HoverColor = Color.FromRgb(page == i ? 0x075599u : 0xEAF3FAu);
            _pages[i].Visible = page == i;
        }
        if (page != 0) StopBrowse();
        else if (!Online && _links.Length == 0) Interfaces();
        if (page == 2) DrawLive();
        Draw();
    }

    internal void ClosePage()
    {
        StopBrowse();
        ClearConfirmation();
        _desk.HideTargets();
    }

    private void Say(string text, bool error = false)
    {
        Notice.ToolTipText = Notice.Text = text;
        Notice.Foreground = Color.FromRgb(error ? 0xB12230u : 0x486076u);
        if (!IsEffectivelyVisible || error || Locked) _desk.Status = text;
        else _desk.Status = Online
            ? $"远程    /    {NameOfTarget}    ·    {(_state?.AllowActivate == true ? "允许切换版本" : "版本切换未开放")}    ·    {(_state?.AllowHistory == true ? "允许查阅归档" : "仅本次结果")}"
            : "Studio    /    管理远程目标";
    }

    private void Draw()
    {
        if (_closed) return;
        if (Online)
        {
            var hello = Client!.Welcome;
            string mode = hello.Mode == "desktop" ? "桌面" : "无界面";
            Identity.ToolTipText = Identity.Text = $"{NameOfTarget}   ·   {HostInput.Text}:{PortInput.Text}    {hello.OS} {hello.Architecture}  /  {mode} Runner";
            LinkState.Text = (_state?.Controller is { } owner ? "控制方 " + owner : "已连接") +
                (_state?.CanAcquire == true ? "   ·   空闲" : "   ·   " + MessageFor(_state?.BlockedBy));
        }
        else
        {
            Identity.Text = Stale ? $"数据已过期    ·    {NameOfTarget}" : "本机仿真    /    管理远程目标";
            LinkState.Text = Locked ? "待复核" : "未连接";
        }
        Identity.Foreground = Color.FromRgb(Stale ? 0xB42339u : 0x075FABu);
        LocalKey.IsEnabled = SelectedTarget && !Locked && !Working;
        bool edit = !Online && !Working && !Locked;
        HostInput.IsEnabled = PortInput.IsEnabled = SavedPick.IsEnabled = edit;
        ForgetKey.IsEnabled = edit && SavedPick.SelectedIndex > 0;
        AliasInput.IsEnabled = !Working && !Locked;
        SaveKey.IsEnabled = Online && !Working && !Locked;
        ConnectKey.IsEnabled = !Online && !Working;
        ConnectKey.Text = Stale ? "重新连接" : "连接";
        DisconnectKey.IsEnabled = Online && !Working && !Locked;
        NetworkPick.IsEnabled = SearchKey.IsEnabled = edit && _links.Length > 0;
        FoundPick.IsEnabled = edit && _found.Length > 0;
        UseFound.IsEnabled = edit && _found.ElementAtOrDefault(FoundPick.SelectedIndex) is { } found &&
            found.Entry.Major is null or 1 && found.Entry.Port > 0 && found.Address != null;
        RecoverKey.IsEnabled = Online && Locked && !Working && _lease == null;
        RecoverKey.Text = _claim != null ? "接回调试" : "查询原任务";
        CancelKey.Visible = Working && !Locked;
        if (_resync) LinkState.Text = "正在同步状态";
        DrawDelivery();
        DrawResults();
        _desk.TargetChanged();
    }

    internal void CancelWork() => _work?.Cancel();

    // One foreground action at a time. Socket delivery and lease renewal are
    // independent so inspecting a waveform cannot block a stop or a heartbeat.
    private void Work<T>(string message, Func<CancellationToken,Task<T>> work, Action<T> accept,
        Action<Exception>? failed = null, bool reading = false)
    {
        if (_work != null || _closed) return;
        var stop = _work = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _reading = reading;
        Say(message);
        Draw();
        _ = Task.Run(async () =>
        {
            T result = default!;
            Exception? issue = null;
            try { result = await work(stop.Token).ConfigureAwait(false); }
            catch (Exception error) when (error is not OutOfMemoryException) { issue = error; }
            void Drop()
            {
                if (result is IDisposable cleanup) cleanup.Dispose();
                stop.Dispose();
            }
            if (!_dispatcher.TryPost(() =>
            {
                if (_closed || _work != stop) { Drop(); return; }
                _work = null;
                _reading = false;
                bool cancelled = stop.IsCancellationRequested;
                stop.Dispose();
                if (issue == null && !cancelled)
                {
                    try { accept(result); }
                    catch (Exception e) when (e is not OutOfMemoryException) { Say(ErrorText(e),true); }
                }
                else
                {
                    if (result is IDisposable cleanup) cleanup.Dispose();
                    var error = issue ?? new OperationCanceledException();
                    Say(Stale && _state != null ? "数据已过期，请重新连接原 Runner。" :
                        cancelled ? "操作已取消。" : ErrorText(error), !cancelled);
                    failed?.Invoke(error);
                }
                Draw();
            })) Drop();
        });
    }

    private static string ErrorText(Exception e) => e switch
    {
        RemoteError remote => MessageFor(remote.Code),
        OperationCanceledException or SocketException or TimeoutException => "连接已中断或超时，请核对地址、端口和 Runner 开关。",
        _ => e.Message
    };

    private static string MessageFor(string? code) => code switch
    {
        "PackageDamaged" => "请在 Runner 本机复核常规版本", "DebugPlanInvalid" => "断点或监视值无效，请检查条件、断点（最多 64 个）和监视变量（最多 32 个）",
        "NoCaller" => "当前已在最外层，不能步出",
        "PackageTooLarge" => "运行包过大", "DiskSpace" => "Runner 存储空间不足", "Quota" => "Runner 候选包已满",
        "PreviousMissing" => "上一个版本缺失，无法保留回退包", "PackageNotFound" => "目标包已不存在，请重新下载",
        "WorkerMissing" => "Runner 未安装脚本宿主", "TransferBusy" => "传输通道占用，请稍后重试",
        "FormatUnsupported" => "运行包格式不受支持", "UnknownTransfer" => "传输已失效，请刷新候选包",
        "UnknownDebug" => "原调试任务已失效，请重新查询", "Capacity" => "Runner 已达到容量上限",
        "IncompleteSnapshot" or "FrameSize" => "现场状态不完整，请重新连接",
        "RunnerBusy" => "现场占用", "Controlled" => "已受控", "LeaseLost" => "控制权已失效，请查询原任务",
        "RevisionChanged" or "StationProfileChanged" or "VersionChanged" => "现场状态已变，请刷新后重新核对",
        "PackageInvalid" or "PackageMismatch" => "运行包内容或摘要不符", "LoadFailed" => "现场装载失败",
        "StationPlanIncompatible" => "台架接线与此包不兼容", "ConfirmStations" => "等待现场核对台架",
        "OperatorRequired" => "需现场扫码、确认或签收", "RecoveryRequired" => "等待现场复核",
        "ScriptUnsupported" => "脚本仅支持常规运行", "InspectionUnsupported" => "记录复算暂不支持远程调试",
        "ParallelUnsupported" => "并行节点暂不支持远程单步", "CompoundUnsupported" => "该目标不支持此工程中的组合、调用或收尾节点",
        "HistoryDenied" => "本机未允许调阅其他批次", "ActivationDenied" => "本机未允许切换常规版本",
        "UnknownStation" => "工位已变，请重新选择", "TargetChanged" or "DifferentRunner" => "目标标识不符，请核对 Runner",
        "VersionMismatch" or "CapabilityMissing" => "协议版本或能力不兼容",
        "StaleDiscovery" => "发现记录已变，请重新查找", "ScopeChanged" => "现场权限已变，请重新读取",
        "StorageUnavailable" => "目标存储不可用", "DebugEnding" or "StalePause" => "停点已失效，请查看最新状态",
        "Archiving" => "正在核对归档", "EvidenceInvalid" => "结果证据不完整", "Disconnected" => "连接已中断",
        null => "只读", _ => "Runner    " + code
    };

    internal void Shutdown()
    {
        if (_closed) return;
        _closed = true;
        StopBrowse();
        _lifetime.Cancel();
        _link?.Dispose();
        _link = null;
        _lifetime.Dispose();
    }
}
