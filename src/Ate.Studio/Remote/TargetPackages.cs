using Ate.Remote;
using Ate.Visual;

namespace Ate.Views;

public sealed partial class RemoteWorkspace
{
    private sealed record Prepared(string File, RunPackage Image, byte[] Bytes, bool Records);
    private sealed record Switch(long Revision, ReleaseInfo Package, bool Rollback);
    private Prepared? _prepared;
    private Remote.Library? _library;
    private ReleaseInfo? _candidate;
    private StationPlanInfo? _plan;
    private string? _station;
    private Switch? _confirm;
    internal StationPlanInfo? Plan => _plan;

    private void InitDelivery()
    {
        CandidatePick.SelectionChanged += (_,_) =>
        {
            if (_binding || Locked || Working) return;
            _candidate = _library?.Candidates.ElementAtOrDefault(CandidatePick.SelectedIndex);
            _plan = null;
            _station = null;
            if (_candidate == null) Draw(); else Describe();
        };
        StationPick.SelectionChanged += (_,_) =>
        {
            if (_binding || Locked) return;
            _station = _plan?.DebugStations.ElementAtOrDefault(StationPick.SelectedIndex);
            Draw();
        };
    }

    private static string PackageName(ReleaseInfo? item) => item == null ? "未设置" :
        $"{item.Name}  v{item.Version}  ·  {item.PackageId[..8]}";

    private void DrawDelivery()
    {
        bool free = !Working && !Locked;
        bool ready = free && Online && !_resync && Client!.Welcome.DynamicStations;
        BuildKey.IsEnabled = free;
        FileKey.IsEnabled = free && _desk.ChooseRemotePackage != null;
        SendKey.IsEnabled = ready && _prepared != null && Client!.Welcome.Formats.Contains(_prepared.Image.FormatName);
        ReloadKey.IsEnabled = Online && !_resync && free;
        CandidatePick.IsEnabled = ready && _library?.Candidates.Length > 0;
        StationPick.IsEnabled = ready && _plan?.DebugStations.Length > 0;
        DebugKey.IsEnabled = CanStart;
        DebugKey.Text = _station == null ? "开始调试" : "调试 " + _station;
        string source = _library?.Source switch { "local" => "临时装载", "review" => "复核中",
            "unconfirmed" => "待确认", "failed" => "装载失败", _ => "现场使用" };
        Effective.Text = source + "    " + PackageName(_state?.Effective);
        bool outdated = Online && _library != null && _library.Effective?.PackageId != _state?.Effective?.PackageId;
        Current.Text = outdated ? "版本已变化，请刷新" : "常规版本    " + PackageName(_library?.Current);
        Previous.Text = outdated ? "" : "上一版本    " + PackageName(_library?.Previous);
        Effective.ToolTipText = _state?.Effective?.PackageId ?? "";
        Current.ToolTipText = _library?.Current?.PackageId ?? "";
        Previous.ToolTipText = _library?.Previous?.PackageId ?? "";
        bool compatible = _plan != null && _plan.StationProfileHash == _state?.StationProfileHash;
        bool change = ready && !outdated && _library != null && _state is { CanAcquire:true,AllowActivate:true };
        ActivateKey.IsEnabled = change && compatible && _plan!.RunRestriction == null && _candidate != null &&
            (_candidate.PackageId != _library?.Current?.PackageId || _candidate.PackageId != _state?.Effective?.PackageId);
        RollbackKey.IsEnabled = change && _library?.Previous != null;
        ActivateKey.ToolTipText = RollbackKey.ToolTipText = _state?.AllowActivate == true ?
            "确认后切换常规版本，不启动测试" : "请在 Runner 本机允许远程切换常规版本";
        PlanText.Text = _plan?.Mode != null
            ? $"{(_plan.Mode == "Independent" ? "独立" : "整批")} · {_plan.StationIds.Length} 工位 · 并发 {_plan.MaxParallel} · 扫码 {string.Join(" ",_plan.ScanOrder)}"
            : _candidate == null ? "尚未选择候选包" : "等待可用台架计划";
        PlanText.ToolTipText = PlanText.Text;
        Restriction.Text = !Online ? "请先连接目标" : _candidate == null ? "下载后可选择候选包" :
            _plan?.DebugRestriction is { } reason ? MessageFor(reason) :
            !compatible ? "请刷新目标台架计划" : !_desk.Matches(_candidate) ? "工程与候选包不一致，请重新生成或打开对应工程" :
            _state?.CanAcquire == true ? "可调试    ·    仅运行选定的一个工位" :
            "支持调试    ·    " + MessageFor(_state?.BlockedBy);
        Restriction.ToolTipText = Restriction.Text;
    }

    private void Prepare(bool build)
    {
        if (Locked || Working) return;
        string? source = null;
        try
        {
            if (!build && (source = _desk.ChooseRemotePackage?.Invoke()) == null) return;
        }
        catch (Exception error) { Say(error.Message,true); return; }
        _prepared = null;
        LocalPackage.ToolTipText = "";
        LocalPackage.Text = "尚未生成或选择有效运行包";
        Contents.Text = "";
        var project = _desk.SnapshotForTarget();
        Work(build ? "正在检查当前工程并生成运行包…" : "正在校验选中的运行包…", token => Task.Run(() =>
        {
            string path;
            if (build)
            {
                VisualRun.Check(project,token);
                path = RunPackage.PublishChecked(Path.Combine(_folder,"packages"),project,token);
            }
            else path = source!;
            var image = RunPackage.Open(path,out var bytes,token);
            bool records = image.Visual is { } p && (p.HasInspectionPlan || p.Tables?.Any(t => t.Records.Length > 0) == true ||
                p.Pcs?.Cases.Any(c => c.Capture != null) == true);
            return new Prepared(path,image,bytes,records);
        },token), prepared =>
        {
            _prepared = prepared;
            var image = prepared.Image;
            LocalPackage.Text = $"{image.Name}   v{image.Version}    ·    {image.PackageId[..12]}";
            LocalPackage.ToolTipText = image.PackageId;
            Contents.Text = $"{prepared.Bytes.Length:N0} 字节   ·   {(image.UsesWorker ? "含脚本" : "无脚本")}   ·   {(prepared.Records ? "含记录" : "无记录")}";
            if (build) _desk.GeneratedPackage(prepared.File);
            if (Online && !Client!.Welcome.Formats.Contains(image.FormatName))
            { Say("此 Runner 不支持该运行包格式。",true); return; }
            Say("请核对目标和包内容。下载后只添加候选包，不会开始测试。");
        });
    }

    private void SendPackage()
    {
        if (_prepared is not { } prepared || Client is not { Connected:true } client || Locked) return;
        Work("正在传输运行包…",token => client.Upload(prepared.Bytes,prepared.Image.FormatName,token,
            () => _dispatcher.TryPost(() =>
            {
                if (!_closed && Client == client && Working) Say("传输结束，Runner 正在核验整包和依赖…");
            })), release =>
        {
            _desk.Log.Write("发布", "远程候选包已就绪    " + PackageName(release));
            ReloadList(release.PackageId, true);
        }, _ => { if (Online) Say("未确认下载结果，请刷新候选列表并核对摘要。",true); });
    }

    private void Reload() => ReloadList(_candidate?.PackageId ?? _prepared?.Image.PackageId);

    private void ReloadList(string? preferred, bool uploaded = false)
    {
        if (Locked || Client is not { Connected:true } client) return;
        Work("正在读取目标版本和台架…", async token =>
        {
            List<ReleaseInfo> items = [];
            Remote.Library page;
            do
            {
                page = await client.Call<Remote.Library>("Packages",new Remote.Page(items.Count,64),token);
                items.AddRange(page.Candidates);
                Protocol.Require(items.Count <= 128 && (page.Next == null || page.Next == items.Count && page.Candidates.Length > 0),
                    "InvalidPage");
            } while (page.Next != null);
            var state = await client.Call<Snapshot>("Snapshot",new Empty(),token);
            return (library:page with { Candidates=items.DistinctBy(c => c.PackageId).ToArray(), Next=null },state);
        }, response =>
        {
            // A version change may finish before the next subscription tick.
            // Refresh the descriptive state without consuming unrendered events.
            var library = _library = response.library;
            if (_state != null && response.state.Revision >= _state.Revision && response.state.Policy == _state.Policy)
                Apply(response.state with { ThroughSeq=_state.ThroughSeq },[]);
            _binding = true;
            var items = library.Candidates;
            _candidate = items.FirstOrDefault(c => c.PackageId == preferred) ??
                items.FirstOrDefault(_desk.Matches) ?? items.FirstOrDefault();
            CandidatePick.Items = items.Select(PackageName).ToArray();
            CandidatePick.SelectedIndex = _candidate == null ? -1 : Array.IndexOf(items,_candidate);
            _binding = false;
            if (_candidate == null)
            {
                SetPlan(null);
                Say("目标暂无候选包。可检查当前工程或选择已有运行包。");
            }
            else Describe(uploaded);
        });
    }

    private void Describe(bool uploaded = false)
    {
        if (_candidate is not { } chosen || Client is not { Connected:true } client) return;
        CandidatePick.ToolTipText = chosen.PackageId;
        Work("正在核对候选包与现场接线…", token => client.Call<StationPlanInfo>("DescribeStations",
            new PackageQuery(chosen.PackageId),token), plan =>
        {
            Protocol.Require(plan.PackageId == chosen.PackageId && plan.StationIds.Length <= 256 &&
                plan.DebugStations.All(plan.StationIds.Contains) && plan.ScanOrder.Order().SequenceEqual(plan.StationIds.Order()),
                "IncompleteSnapshot");
            SetPlan(plan);
            Say((uploaded ? "下载已就绪，常规版本未改变。  " : "已核对台架。  ") +
                (plan.DebugRestriction != null ? MessageFor(plan.DebugRestriction) : "请选择调试工位。"));
        }, _ => SetPlan(null));
    }

    private void SetPlan(StationPlanInfo? plan)
    {
        _plan = plan;
        _binding = true;
        var ids = plan?.DebugStations ?? [];
        StationPick.Items = ids;
        _station = ids.FirstOrDefault(id => id == (_station ?? _desk.Station)) ?? ids.FirstOrDefault();
        StationPick.SelectedIndex = _station == null ? -1 : Array.IndexOf(ids,_station);
        _binding = false;
    }

    private void ConfirmSwitch(bool rollback)
    {
        var package = rollback ? _library?.Previous : _candidate;
        if (package == null || _state == null || Working || Locked) return;
        _confirm = new(_state.Revision,package,rollback);
        ConfirmTitle.Text = (rollback ? "回退常规版本" : "切换常规版本") + "    /    " + NameOfTarget;
        ConfirmFrom.Text = $"现场使用    {PackageName(_state.Effective)}\n常规版本    {PackageName(_library?.Current)}";
        ConfirmTo.Text = $"切换为    {package.Name}   v{package.Version}\n{package.PackageId}";
        ConfirmScope.Text = $"目标    {HostInput.Text}:{PortInput.Text}    ·    {Client!.Target.RunnerId:N}";
        Approval.Visible = true;
        Delivery.IsEnabled = false;
        Draw();
    }

    private void ClearConfirmation()
    {
        Approval.Visible = false;
        Delivery.IsEnabled = true;
        _confirm = null;
    }

    private void Confirmed()
    {
        var change = _confirm;
        ClearConfirmation();
        if (change == null || _resync || _state?.Revision != change.Revision || _state.AllowActivate != true || Locked || Working)
        { Say("现场状态已改变，请刷新后重新确认。",true); Draw(); return; }
        Activate(change);
    }
}
