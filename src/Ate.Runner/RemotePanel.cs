using System.Net;
using System.Net.Sockets;
using Ate.Controls;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Runner;

public sealed partial class RemotePanel : ContainerControl
{
    private readonly RunnerHost _host;
    private readonly RunnerWindow _view;
    private readonly GuiWindow _window;
    private readonly Button _entry, _stop;
    private readonly Border _container;
    private RemoteAccess Access => _host.Access;
    private RunnerBench Bench => _host.Bench;
    private string Settings => Path.Combine(_host.Instance.State, "address.json");
    private sealed record Address(string IP, int Port);
    private Address _last = new("127.0.0.1", 48020);
    private string[] _links = [];
    private bool _binding;

    internal RemotePanel(RunnerHost host, RunnerWindow view, GuiWindow window)
    {
        InitializeLayout();
        (_host, _view, _window) = (host, view, window);
        _entry = view.Find<Button>("RemoteKey");
        _entry.Visible = true;
        _container = view.Find<Border>("RemoteHost");
        _container.Child = this;
        _stop = view.Find<Button>("DebugStop");
        DesktopIcons.Attach(_entry, "remote", 20);
        DesktopIcons.Attach(_stop, "stop", 20);
        DesktopIcons.Attach(HaltKey, "stop");
        DesktopIcons.Attach(ReturnKey, "home");
        DesktopIcons.Attach(ReloadLinks, "retry");
        _stop.Click += (_, _) => Halt();
        _entry.Click += (_, _) => ShowPanel(!_container.Visible);
        AllowVersions.Observe(ToggleButton.IsCheckedProperty, _ => Policy());
        AllowArchive.Observe(ToggleButton.IsCheckedProperty, _ => Policy());
        Access.Changed += Refresh;
        Bench.Changed += Refresh;
        Bench.JobChanged += Job;
        try
        {
            if (File.Exists(Settings))
            {
                var saved = Durable.Read<Address>(Settings);
                if (IPAddress.TryParse(saved.IP, out _) && saved.Port is > 0 and <= 65535) _last = saved;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { Message("已忽略无法读取的地址设置。", true); }
        PortInput.Text = _last.Port.ToString();
        Refresh();
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));

    internal void Detach()
    {
        Access.Changed -= Refresh;
        Bench.Changed -= Refresh;
        Bench.JobChanged -= Job;
    }

    private void Job(RunnerJob job)
    {
        if (!_window.IsClosed && _container.Visible) Refresh();
    }

    private void ShowPanel(bool visible)
    {
        _window.VirtualKeyboard.Hide();
        if (visible && Access.Endpoint == null) LoadLinks();
        foreach (var key in new[] { "PackageBar", "Body", "MonitorBar", "Actions" })
            _view.Find<Grid>(key).IsEnabled = !visible;
        _view.Find<ViewDeck>("Deck").IsEnabled = !visible;
        _view.Find<MonitorView>("Monitor").IsEnabled = !visible;
        _container.Visible = visible;
        _view.Find<Button>("EnvironmentKey").IsEnabled = !visible && _view.ViewModel.CanBind;
        if (visible) Refresh();
    }

    private void HidePanel() => ShowPanel(false);

    private void Message(string text, bool error = false)
    {
        Notice.ToolTipText = Notice.Text = text;
        Notice.Foreground = Color.FromRgb(error ? 0xB12230u : 0x486076u);
    }

    private void LoadLinks()
    {
        try
        {
            string preferred = _links.ElementAtOrDefault(InterfacePick.SelectedIndex) ?? _last.IP;
            var links = Remote.NetworkLink.Available().OrderBy(l => l.Address.AddressFamily != AddressFamily.InterNetwork)
                .ThenBy(l => !IPAddress.IsLoopback(l.Address)).ToArray();
            _links = links.Select(l => l.Address.ToString()).ToArray();
            InterfacePick.Items = links.Select(l => l.Address + "  ·  " +
                (IPAddress.IsLoopback(l.Address) ? "仅本机" : l.Name)).ToArray();
            InterfacePick.SelectedIndex = Array.IndexOf(_links, preferred);
            if (InterfacePick.SelectedIndex < 0) Message("请明确选择可用的本机网卡。", true);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Message(e.Message, true); }
    }

    private void Policy()
    {
        if (!_binding && Access.Endpoint != null)
            Access.SetPolicy(AllowVersions.IsChecked, AllowArchive.IsChecked);
    }

    private void Toggle()
    {
        if (Access.Endpoint != null)
        {
            Access.Disable();
            Message("已关闭远程访问。常规测试不受影响。");
            return;
        }
        if (_links.ElementAtOrDefault(InterfacePick.SelectedIndex) is not { } ip ||
            !int.TryParse(PortInput.Text, out int port) || port is < 1 or > 65535)
        {
            Message("请选择网卡，并输入 1 至 65535 之间的端口号。", true);
            return;
        }
        try
        {
            Access.Enable(ip, port);
            _last = new(ip, port);
            Message("已开启。离开此页仍可连接，退出 Runner 时自动关闭。");
            try { Durable.Write(Settings, _last, replace:true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Message("已开启，未能保存地址和端口。", true); }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Message("开启失败，检查网卡和端口。" + error.Message, true); }
    }

    private void Halt()
    {
        if (Access.ActiveDebug is { } active) Access.StopDebug(active.DebugId);
    }

    private static string Describe(Remote.ReleaseInfo? package) => package == null
        ? "未设置" : $"{package.Name}  v{package.Version}  ·  {package.PackageId[..8]}";

    private void Refresh()
    {
        if (_window.IsClosed) return;
        bool open = Access.Endpoint != null;
        var debug = Access.ActiveDebug;
        _entry.Text = debug != null ? "调试 · " + debug.StationId : !open ? "远程调试" : "远程已开 · " + Access.Connections;
        _entry.Foreground = open ? Color.FromRgb(0x74E4DD) : Color.White;
        _entry.ToolTipText = open ? $"远程调试已开启   {Access.Endpoint}   控制方 {Access.Controller ?? "无"}" : "开启远程调试或管理常规版本";
        _stop.Visible = debug != null;
        _view.Find<Button>("StopKey").Visible = debug == null;
        _stop.IsEnabled = HaltKey.IsEnabled = debug != null && debug.Phase is not ("stopping" or "archiving");
        ListenStatus.Text = open ? $"已开启    {Access.Endpoint}    ·    {Access.Connections} 个连接" : "已关闭    ·    仅允许本机操作";
        ListenKey.Text = open ? "关闭远程调试" : "开启远程调试";
        ReloadLinks.IsEnabled = PortInput.IsEnabled = InterfacePick.IsEnabled = !open;
        AllowVersions.IsEnabled = AllowArchive.IsEnabled = open;
        _binding = true;
        AllowVersions.IsChecked = Access.AllowActivate;
        AllowArchive.IsChecked = Access.AllowHistory;
        _binding = false;
        DiscoveryStatus.Text = "局域网发现    " + Access.Discovery;
        var library = _host.Library.Describe(Bench, new(0,1));
        LiveRelease.ToolTipText = library.Effective?.PackageId ?? "";
        LiveRelease.Text = (library.Source == "local" ? "临时装载  " : "正在使用  ") + Describe(library.Effective);
        CurrentRelease.ToolTipText = library.Current?.PackageId ?? "";
        CurrentRelease.Text = "常规版本  " + Describe(library.Current);
        PreviousRelease.ToolTipText = library.Previous?.PackageId ?? "";
        PreviousRelease.Text = "上一版本  " + Describe(library.Previous);
        bool available = Bench.CanChange && !Bench.Occupied && !_host.Library.Damaged;
        PromoteKey.IsEnabled = available && library.Effective != null && library.Source == "local";
        RestoreKey.Text = library.Current == null ? "卸载临时包" : "恢复当前版本";
        RestoreKey.IsEnabled = available && (library.Source is "local" or "unconfirmed" or "failed" ||
            library.Current != library.Effective);
        ControlStatus.Text = "控制方    " + (Access.Controller ?? (debug?.Lost == true ? "失联，等待接回" : "无"));
        SessionStatus.Text = debug != null ? $"调试工位 {debug.StationId}    ·    {Remote.StatusText.Phase(debug.Phase)}" :
            Bench.Occupied ? "常规任务占用中，可旁观" : Bench.BlockReason ?? $"候选包    {_host.Library.Count} 个";
        if (Access.AuditFailed) Message("审计记录写入失败，请检查数据目录。", true);
        else if (Bench.Blocked) Message("存在中断批次，请在本机复核。", true);
        else if (Notice.Text.Length == 0) Message("额外授权仅在本次开启期间有效。调试结束后请及时关闭。");
    }

    private void ConfirmVersion(bool promote)
    {
        var revision = Bench.Revision;
        var library = _host.Library.Describe(Bench, new(0,1));
        var dialog = new ContentDialog
        {
            Title = promote ? "设为常规版本？" : library.Current == null ? "卸载临时包？" : "恢复常规版本？",
            Content = new TextBlock { Wrap = true, Text = promote
                ? $"当前 {Describe(library.Current)}\n设为 {Describe(library.Effective)}"
                : $"结束本次装载，使用现有台架重新核对。\n恢复 {Describe(library.Current)}" },
            PrimaryButtonText = "确认", SecondaryButtonText = "取消", PreferredSize = new(480, 220)
        };
        _ = dialog.ShowOverlayAsync(_window).ContinueWith(done => _window.Application.Dispatcher.TryPost(() =>
        {
            if (_window.IsClosed || !done.IsCompletedSuccessfully || done.Result != ContentDialogResult.Primary) return;
            if (revision != Bench.Revision || !Bench.CanChange || Bench.Occupied)
            { Message("现场状态已改变，请重新确认。", true); return; }
            try
            {
                if (promote) _host.Promote(); else _host.Library.Restore(Bench, confirm:true);
                Message(Bench.BlockReason ?? "已更新常规版本。", Bench.BlockReason != null);
                Refresh();
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Message(e.Message, true); }
        }));
    }
}
