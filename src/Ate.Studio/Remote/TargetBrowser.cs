using System.Net;
using System.Text.Json;
using Ate.Remote;
using SimpleSharp.Gui.Controls;

namespace Ate.Views;

public sealed partial class RemoteWorkspace
{
    private sealed record SavedTarget(string Name, string Host, int Port, Guid Id);
    private sealed record FoundTarget(NetworkLink Link, DiscoveryEntry Entry, IPAddress? Address);
    private readonly List<SavedTarget> _saved = [];
    private NetworkLink[] _links = [];
    private FoundTarget[] _found = [];
    private FoundTarget? _discovered;
    private Guid? _expected;
    private Discovery? _browse;
    private string Addresses => Path.Combine(_folder, "targets.json");

    private void InitNetwork()
    {
        try
        {
            if (File.Exists(Addresses))
            {
                var targets = JsonSerializer.Deserialize<SavedTarget[]>(File.ReadAllBytes(Addresses));
                if (targets != null) _saved.AddRange(targets.Where(t => t is
                    { Host.Length: >0 and <=253, Name.Length: >0 and <=40, Port: >0 and <=65535 } && t.Id != Guid.Empty).Take(32));
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        { SavedHint.Text = "地址记录不可用，可手动连接。"; }
        SavedList(0);
        SavedPick.SelectionChanged += (_,_) =>
        {
            if (_binding) return;
            _discovered = null;
            var target = _saved.ElementAtOrDefault(SavedPick.SelectedIndex - 1);
            _expected = target?.Id;
            if (target != null)
            {
                HostInput.Text = target.Host;
                PortInput.Text = target.Port.ToString();
            }
            AliasInput.Text = target?.Name ?? "";
            SavedHint.Text = target == null ? "连接后可保存地址和 Runner 标识" : "已绑定 Runner   " + target.Id.ToString("N")[..12];
            Draw();
        };
        NetworkPick.SelectionChanged += (_,_) => { if (!_binding) { StopBrowse(); Draw(); } };
        FoundPick.SelectionChanged += (_,_) => { if (!_binding) Draw(); };
        foreach (var input in new[] { HostInput, PortInput })
            input.Observe(TextBox.TextProperty, _ =>
            {
                if (_binding) return;
                _discovered = null;
                if (!Locked && SavedPick.SelectedIndex == 0) _expected = null;
            });
        SearchStatus.Text = "选择本机网卡后查找";
    }

    private void SavedList(int index)
    {
        _binding = true;
        SavedPick.Items = new[] { "手动输入地址" }.Concat(_saved.Select(t => $"{t.Name}    {t.Host}:{t.Port}")).ToArray();
        SavedPick.SelectedIndex = index;
        _binding = false;
    }

    private void WriteList(SavedTarget[] values, int index)
    {
        Directory.CreateDirectory(_folder);
        string staged = Addresses + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(staged,JsonSerializer.SerializeToUtf8Bytes(values));
            File.Move(staged,Addresses,true);
        }
        finally { File.Delete(staged); }
        _saved.Clear();
        _saved.AddRange(values);
        SavedList(index);
        _expected = _saved.ElementAtOrDefault(index - 1)?.Id;
        Draw();
    }

    private void SaveTarget()
    {
        if (Client is not { Connected:true } client) return;
        try
        {
            string name = NameOfTarget.Trim();
            if (name.Length is 0 or > 40 || name.Any(char.IsControl)) throw new InvalidDataException("请输入不超过 40 字的目标别名。");
            var target = new SavedTarget(name,HostInput.Text.Trim(),int.Parse(PortInput.Text),client.Target.RunnerId);
            var others = _saved.Where(t => t.Id != target.Id || t.Name != name).ToArray();
            if (others.Length >= 32) throw new InvalidDataException("最多保存 32 个目标。");
            WriteList([target,..others],1);
            SavedHint.Text = "已绑定 Runner   " + target.Id.ToString("N")[..12];
            Say("已保存目标。连接时将核对 Runner 标识。");
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Say(e.Message,true); }
    }

    private void Forget()
    {
        if (SavedPick.SelectedIndex <= 0 || Online || Locked) return;
        try
        {
            WriteList(_saved.Where((_,i) => i != SavedPick.SelectedIndex-1).ToArray(),0);
            AliasInput.Text = "";
            SavedHint.Text = "连接后可保存地址和 Runner 标识";
            Say("已移除本机保存的地址。");
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Say(e.Message,true); }
    }

    private void Interfaces()
    {
        try
        {
            _links = NetworkLink.Available().Where(l => l.Multicast).OrderBy(l => l.Address.GetAddressBytes().Length).ToArray();
            _binding = true;
            NetworkPick.Items = _links.Select(l => $"{l.Name}    {l.Address}").ToArray();
            NetworkPick.SelectedIndex = _links.Length > 0 ? 0 : -1;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _links = []; }
        finally { _binding = false; }
        if (_links.Length == 0) SearchStatus.Text = "没有可用的组播网卡，请手动输入地址。";
    }

    private void Browse()
    {
        if (_links.ElementAtOrDefault(NetworkPick.SelectedIndex) is not { } link) return;
        StopBrowse();
        try
        {
            SearchStatus.Text = "正在查找，空列表时可直接输入地址。";
            Discovery? current = null;
            _browse = current = Discovery.Browse(link,
                entries => _dispatcher.TryPost(() =>
                {
                    if (!_closed && _browse == current) ShowFound(link,entries);
                }), () => _dispatcher.TryPost(() =>
                {
                    if (_closed || _browse != current) return;
                    StopBrowse();
                    SearchStatus.Text = "发现不可用，请手动连接。";
                }));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { SearchStatus.Text = "发现不可用，请手动连接。"; }
    }

    private void ShowFound(NetworkLink link, DiscoveryEntry[] entries)
    {
        var prev = _found.ElementAtOrDefault(FoundPick.SelectedIndex);
        _found = entries.SelectMany(e => e.Addresses.Cast<IPAddress?>().DefaultIfEmpty()
            .Select(a => new FoundTarget(link,e,a))).ToArray();
        _binding = true;
        FoundPick.Items = _found.Select(f =>
        {
            var e = f.Entry;
            string mode = !e.Complete ? "信息不全" : e.Major != 1 ? "不兼容" : e.Mode == "desktop" ? "桌面" : "无界面";
            return $"{mode}   {f.Address}:{e.Port}    {e.Instance}";
        }).ToArray();
        int original = Array.FindIndex(_found,f => prev != null && f.Entry.Instance == prev.Entry.Instance &&
            Equals(f.Address,prev.Address) && f.Entry.Port == prev.Entry.Port);
        FoundPick.SelectedIndex = _found.Length == 0 ? -1 : Math.Max(0,original);
        _binding = false;
        SearchStatus.Text = $"发现 {_found.Length} 个地址    ·    连接时重新解析";
        Draw();
    }

    private void SelectFound()
    {
        if (_found.ElementAtOrDefault(FoundPick.SelectedIndex) is not { Address:not null } item) return;
        SavedPick.SelectedIndex = 0;
        _expected = null;
        _binding = true;
        HostInput.Text = item.Address.ToString();
        PortInput.Text = item.Entry.Port.ToString();
        AliasInput.Text = "";
        _binding = false;
        _discovered = item;
        SavedHint.Text = "已选择局域网地址，连接时将核对监听标识。";
        Say("请核对目标后点击连接。");
    }

    private void StopBrowse()
    {
        var browser = _browse;
        _browse = null;
        browser?.Dispose();
        if (_found.Length == 0 && browser == null) return;
        _found = [];
        _binding = true;
        FoundPick.Items = Array.Empty<string>();
        FoundPick.SelectedIndex = -1;
        _binding = false;
        SearchStatus.Text = "选择本机网卡后查找";
    }

    private void Connect()
    {
        string host = HostInput.Text.Trim();
        if (Online || Working) return;
        if (!int.TryParse(PortInput.Text,out int port) || port is < 1 or > 65535 || host.Length is 0 or > 253)
        { Say("请输入主机名或 IP 地址，端口号应在 1 至 65535 之间。",true); return; }
        var found = Locked ? null : _discovered;
        var pin = _attempt?.Target.RunnerId ?? _expected;
        var previous = _lastTarget;
        var cursor = _resync ? null : _state;
        SelectedTarget = true;
        StopBrowse();
        Work("正在核对 Runner…",async token =>
        {
            if (found?.Address != null)
                await Discovery.Resolve(found.Link,found.Entry,found.Address,token);
            var client = await RemoteClient.Connect(host,port,token,expectedRunnerId:pin,
                announcedListener:found?.Entry.ListenerId);
            return await TargetConnection.Open(client,_dispatcher,previous,cursor,token);
        }, link =>
        {
            var client = link.Client;
            if (Locked && client.Target != _attempt!.Target)
            {
                link.Dispose();
                Say("原 Runner 已重启或更换监听，请先在现场复核原任务。",true);
                ReviewNeeded();
                return;
            }
            if (_lastTarget != client.Target) ResetTarget();
            _lastTarget = client.Target;
            _link = link;
            _discovered = null;
            _expected = client.Target.RunnerId;
            Subscribe(link.Initial,link.Resumed);
            link.Listen(feed => { if (_link == link) Receive(feed); }, () => { if (_link == link) Lost(); });
            if (!Online) return;
            SavedHint.Text = "Runner    " + client.Target.RunnerId.ToString("N")[..12];
            if (Locked)
            {
                Say("已重连。请查询原任务，确认后接回。");
                Recover();
            }
            else
            {
                Page(1);
                Reload();
            }
        });
    }

    private Remote.Target? _lastTarget;

    private void Lost()
    {
        if (_closed) return;
        _link?.Dispose();
        _link = null;
        _subscription = Guid.Empty;
        _deferred.Clear();
        _lease = null;
        _heart?.Cancel();
        _claim = null;
        _signal = false;
        _resuming = null;
        ClearConfirmation();
        if (!Locked || _reading) _work?.Cancel();
        ClearResults();
        Say("连接已断开，数据已过期。" + (Locked ? "请重新连接并查询原任务。" : "请核对 Runner 开关和网络。"), true);
        Draw();
    }

    private void Disconnect()
    {
        if (Locked || Working) return;
        Lost();
        Say("已断开连接，数据已过期。可重新连接或切回本机。");
    }

    private void Local()
    {
        if (Locked || Working) return;
        _link?.Dispose();
        _link = null;
        SelectedTarget = false;
        _subscription = Guid.Empty;
        _lastTarget = null;
        ResetTarget();
        ClosePage();
        _desk.TargetChanged();
        _desk.Status = "已切回本机仿真";
    }

    private void ResetTarget()
    {
        _state = null;
        _library = null;
        _candidate = null;
        _binding = true;
        CandidatePick.Items = Array.Empty<string>();
        CandidatePick.SelectedIndex = -1;
        CandidatePick.ToolTipText = "";
        _binding = false;
        SetPlan(null);
        _debug = null;
        _previousDebug = null;
        _lastQuery = null;
        ClearLive();
        ClearResults();
        _desk.ClearRemoteValues();
    }
}
