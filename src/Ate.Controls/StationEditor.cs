using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Controls;

// The editor owns a draft. Only a fully validated profile leaves it.
public sealed partial class StationEditor : ContainerControl
{
    private static readonly string[] Modes = ["整批启动", "独立启动"];
    private static readonly string[] Sharing = ["整机分时", "独立通道"];
    private readonly StationPlan? _program;
    private readonly Func<bool, string?>? _choose;
    private readonly Action<StationProfile> _validate;
    private readonly Action<StationProfile?> _apply;
    private readonly Action _close;
    private sealed record Wiring(string Name, int Access, string Capacity, string Channel);
    private sealed record Row(TextBox Device, ComboBox Sharing, TextBox Capacity, TextBox Channel)
    {
        public Wiring Read() => new(Device.Text.Trim(), Sharing.SelectedIndex, Capacity.Text.Trim(), Channel.Text.Trim());
    }
    private readonly Dictionary<(string Role, string Id), Wiring> _draft = [];
    private readonly Dictionary<string, Row> _rows = [];
    private InstrumentRole[] _roles = [];
    private string[] _ids = [];
    private InstrumentRole? _editing;
    private bool _loading;

    public StationEditor(StationPlan? program, StationProfile? profile, Func<bool, string?>? choose,
        Action<StationProfile> validate, Action<StationProfile?> apply, Action close)
    {
        InitializeLayout();
        (_program, _choose, _validate, _apply, _close) = (program, choose, validate, apply, close);
        Mode.Items = Modes;
        Access.Items = Sharing;
        Role.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            Store();
            ShowRole();
        };
        Access.SelectionChanged += (_, _) => Same.IsEnabled = Access.SelectedIndex == 0 || _ids.Length == 1;
        Import.IsEnabled = Export.IsEnabled = choose != null;
        Load(profile);
        Message("配置仅用于本机。导出后可在其他台架打开，程序包保持不变。");
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));

    private void Message(string text, bool error = false)
    {
        Feedback.Foreground = Color.FromRgb(error ? 0xB12230u : 0x3D5B73u);
        Feedback.ToolTipText = Feedback.Text = text;
    }

    private void Try(Action edit)
    {
        try { edit(); }
        catch (Exception ex) { Message(ex.Message, true); }
    }

    private void Load(StationProfile? profile)
    {
        _draft.Clear();
        _ids = profile?.Stations.ToArray() ?? _program?.ScanOrder.ToArray() ?? ["A","B","C","D"];
        Mode.SelectedIndex = (int)(profile?.Mode ?? StationMode.Batch);
        ParallelInput.Text = (profile?.MaxParallel ?? Math.Min(8, _ids.Length)).ToString();
        foreach (var map in profile?.Mappings ?? [])
            foreach (var (id, channel) in map.Ports)
                _draft[(map.Role, id)] = new(map.Resource, (int)map.Access, map.Capacity.ToString(), channel.ToString());
        var known = _program?.Roles.ToArray() ?? [];
        var missing = _draft.Keys.Select(k => k.Role).Distinct().Where(role => !known.Any(r => r.Id == role));
        _roles = [..known, ..missing.Select(r => new InstrumentRole(r, r + " · 未匹配", "", ""))];
        _loading = true;
        Role.Items = _roles.Select(r => r.Title).ToArray();
        Role.SelectedIndex = _roles.Length == 0 ? -1 : 0;
        _loading = false;
        ShowIds();
        ShowRole();
    }

    private void ShowIds()
    {
        Total.Text = $"当前 {_ids.Length} 个工位";
        CountInput.Text = _ids.Length.ToString();
        Names.Text = string.Join(", ", _ids);
    }

    private void Store()
    {
        if (_editing == null) return;
        foreach (var (id, row) in _rows)
        {
            var wire = row.Read();
            var key = (_editing.Id, id);
            if (wire.Name.Length == 0) _draft.Remove(key);
            else _draft[key] = wire;
        }
    }

    private void ShowRole()
    {
        _rows.Clear();
        _editing = _roles.ElementAtOrDefault(Role.SelectedIndex);
        Table.Visible = Role.IsEnabled = ClearWiring.IsEnabled = _editing != null;
        NoRoles.Visible = !Table.Visible;
        if (_editing is not { } role)
        {
            RoleHint.Text = "可先设置工位数和启动方式。";
            NoRoles.Text = _program == null ? "装载运行包后可分配仪器接线。" : "当前程序未使用仪器或采集节点。";
            return;
        }

        Role.ToolTipText = role.Title;
        string hint = role.Resource == "" ? "程序默认模拟值" : $"默认  {role.Resource}  {role.Channel}";
        int count = _draft.Keys.Count(k => k.Role == role.Id);
        RoleHint.ToolTipText = RoleHint.Text = $"{hint}\n已分配 {count} / {_ids.Length} 个工位\n多台仪器可逐行设置。";
        var first = _draft.GetValueOrDefault((role.Id, _ids[0]));
        Device.Text = first?.Name ?? (role.Resource.Length > 0 && !role.Resource.Contains("{station}") ? role.Resource : "DAQ1");
        Access.SelectedIndex = first?.Access ?? 0;
        Same.IsEnabled = Access.SelectedIndex == 0 || _ids.Length == 1;
        Capacity.Text = first?.Capacity ?? _ids.Length.ToString();

        var table = new Grid { RowSpec = string.Join(",", _ids.Select(_ => "38")), RowSpacing = 4 };
        foreach (var id in _ids)
        {
            var item = _draft.GetValueOrDefault((role.Id, id));
            TextBox Box(string title, string value) => new() { Text = value, AccessibleName = id + " " + title };
            var name = new TextBlock { Text = id, ToolTipText = id, FontSize = 14, VerticalAlignment = Alignment.Center,
                Margin = new(6, 0), ScrollOnOverflow = true, Wrap = false };
            var row = new Row(Box("仪器", item?.Name ?? ""),
                new() { Items = Sharing, SelectedIndex = item?.Access ?? 0, AccessibleName = id + " 共享方式" },
                Box("通道总数", item?.Capacity ?? "1"), Box("通道号", item?.Channel ?? "1"));
            var line = new Grid { ColumnSpec = "*,2*,126,66,70", ColumnSpacing = 6 };
            Grid.SetColumn(row.Device, 1);
            Grid.SetColumn(row.Sharing, 2);
            Grid.SetColumn(row.Capacity, 3);
            Grid.SetColumn(row.Channel, 4);
            line.Add(name, row.Device, row.Sharing, row.Capacity, row.Channel);
            Grid.SetRow(line, _rows.Count);
            table.Add(line);
            _rows.Add(id, row);
        }
        Rows.Content = table;
    }

    private void GenerateIds() => Try(() =>
    {
        int count = Number(CountInput.Text, StationProfile.Maximum, "工位数");
        bool grow = ParallelInput.Text == _ids.Length.ToString();
        SetIds(Enumerable.Range(1, count).Select(i => $"S{i:00}").ToArray());
        if (grow) ParallelInput.Text = Math.Min(8, count).ToString();
    });

    private void UpdateOrder() => Try(() => SetIds(ParseIds()));

    private string[] ParseIds() => Names.Text.Split([',', '，', ' ', '\t', '\n', '\r'],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void SetIds(string[] ids)
    {
        new StationProfile(ids, StationMode.Batch, 1, []).Validate();
        Store();
        _ids = ids;
        if (int.TryParse(ParallelInput.Text, out int n) && n > ids.Length) ParallelInput.Text = ids.Length.ToString();
        foreach (var key in _draft.Keys.Where(k => !ids.Contains(k.Id)).ToArray()) _draft.Remove(key);
        ShowIds();
        ShowRole();
        Message("工位已更新。请核对各仪器的通道分配。");
    }

    private void ClearRole()
    {
        if (_editing == null) return;
        foreach (var id in _ids) _draft.Remove((_editing.Id, id));
        ShowRole();
        Message("已还原所选仪器的默认接线。");
    }

    private void Fill(bool sequential) => Try(() =>
    {
        if (_editing == null) return;
        if (!ParseIds().SequenceEqual(_ids)) throw new InvalidDataException("请先更新工位列表。");
        string name = Device.Text.Trim();
        if (name == "") throw new InvalidDataException("请指定实际仪器名。");
        int capacity = Number(Capacity.Text, 4096, "通道总数");
        if (sequential && capacity < _ids.Length) throw new InvalidDataException("通道数不足。可在下表逐个填写各台仪器和通道。");
        for (int i = 0; i < _ids.Length; i++)
            _draft[(_editing.Id, _ids[i])] = new(name, Access.SelectedIndex, capacity.ToString(), sequential ? (i + 1).ToString() : "1");
        ShowRole();
        Message("已填入下表。每行可分别修改仪器与通道，应用后生效。");
    });

    private static int Number(string text, int max, string label) =>
        int.TryParse(text, out int n) && n >= 1 && n <= max ? n :
            throw new InvalidDataException($"{label}须为 1 到 {max} 的整数。");

    private StationProfile Build()
    {
        var ids = ParseIds();
        if (!ids.SequenceEqual(_ids)) SetIds(ids);
        else if (CountInput.Text.Trim() != _ids.Length.ToString())
            throw new InvalidDataException("请先点“生成工位”，或将工位数改回 " + _ids.Length + "。");
        Store();
        var mappings = _draft.GroupBy(x => (x.Key.Role, x.Value.Name, x.Value.Access, x.Value.Capacity))
            .Select(g => new InstrumentMapping(g.Key.Role, g.Key.Name, (InstrumentAccess)g.Key.Access,
                Number(g.Key.Capacity, 4096, g.Key.Name + " 通道总数"),
                g.ToDictionary(x => x.Key.Id, x => Number(x.Value.Channel, 4096, x.Key.Id + " 通道号")))).ToArray();
        var result = new StationProfile(_ids, (StationMode)Mode.SelectedIndex,
            Number(ParallelInput.Text, _ids.Length, "并发上限"), mappings);
        result.Validate();
        _validate(result);
        return result;
    }

    private void OpenFile() => Try(() =>
    {
        if (_choose?.Invoke(false) is not { } path) return;
        var profile = StationProfile.Read(path);
        Load(profile);
        Message($"已打开 {Path.GetFileName(path)}。应用前请核对工位顺序和接线。");
    });

    private void SaveFile() => Try(() =>
    {
        var profile = Build();
        if (_choose?.Invoke(true) is not { } path) return;
        profile.Save(path);
        Message("已导出 " + Path.GetFileName(path));
    });

    private void Apply() => Try(() => { _apply(Build()); _close(); });
    private void UseDefault() => Try(() => { _apply(null); _close(); });
    private void Cancel() => _close();
}
