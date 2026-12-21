using System.Globalization;
using Ate.Controls;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string?>? ChooseWaveCsv;

    private void EditWaves(string roleId, int slot = 0)
    {
        var original = Project;
        var role = original.DeviceRoles!.Single(r => r.Id == roleId);
        void Close(PeriodicWave[]? waves)
        {
            if (waves != null)
            {
                if (!ReferenceEquals(original, Project))
                    throw new InvalidDataException("工程已经更改，请取消并重新打开任意波编辑器。");
                var changed = role with { Waveforms = waves.Length == 0 ? null : waves };
                var updated = original with { DeviceRoles = original.DeviceRoles!.Select(r => r == role ? changed : r).ToArray() };
                _ = StationPlan.For(updated,Stations);
                Edit(updated);
                Status = $"已保存 {role.Id} 的 {waves.Length} 条任意波，选择波形步骤可引用这些槽。";
            }
            ShowSettings(null);
        }
        ShowSettings(new WaveEditor(original,role,slot,ChooseWaveCsv,Close).Content);
    }
}

internal sealed class WaveEditor
{
    private readonly VisualProject _project;
    private readonly DeviceRole _role;
    private readonly PeriodicWave[] _bank;
    private readonly Action<PeriodicWave[]?> _close;
    private readonly PeriodicWavePlot _plot = new() { Name = "WavePlot", Height = 282 };
    private readonly ComboBox _stored = new() { Name = "WaveLibrary", AccessibleName = "已保存波形", Height = 35 };
    private readonly TextBox _slot = Field("WaveSlot","槽号"), _name = Field("WaveName","波形名称"),
        _count = Field("WaveCount","生成点数"), _index = Field("WaveIndex","点序号"), _value = Field("WaveValue","归一化值");
    private readonly TextBlock _status = StudioUi.Text(""), _summary = StudioUi.Text("",15,StudioUi.Accent),
        _references = StudioUi.Text("",14,StudioUi.Danger);
    private readonly Button _remove, _apply, _confirm;
    private readonly int _maximum;
    private PeriodicWave? _editing;
    private Action? _pending;
    private bool _dirty;
    internal Control Content { get; }

    private static TextBox Field(string key,string label) =>
        new() { Name = key, AccessibleName = label, Height = 35 };

    private static Grid Row(string columns,params Control[] items)
    {
        var row = StudioUi.Columns(columns,items);
        row.RowSpec = "auto";
        return row;
    }

    private Button Button(string key,string text,Action command,bool primary = false)
    {
        var button = StudioUi.Command(text,() =>
        {
            try { command(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                ResetConfirm();
                Message(e.Message,true);
            }
        },primary);
        button.Name = key;
        return button;
    }

    internal WaveEditor(VisualProject project,DeviceRole role,int slot,Func<string?>? choose,Action<PeriodicWave[]?> close)
    {
        _project = project;
        _role = role;
        _close = close;
        _maximum = role.Driver.Domain.MaxWaveSlot;
        _bank = (role.Waveforms ?? []).OrderBy(w => w.Slot).ToArray();
        _status.Name = "WaveStatus";
        _references.Name = "WaveReferences";
        _summary.Name = "WaveSummary";
        _apply = Button("ApplyWave","应用到工程",Apply,true);
        _remove = Button("RemoveWave","删除槽",Remove);
        _remove.Foreground = StudioUi.Danger;
        _confirm = Button("ConfirmWave","确认替换",() => _pending?.Invoke(),true);
        var cancel = Button("CancelWave","取消",() => close(null));
        var header = StudioUi.Header("signal","任意波编辑器",StudioUi.Bar(8,cancel,_apply,_confirm));
        _stored.Items = _bank.Length == 0 ? ["暂无已保存波形"] :
            _bank.Select(w => $"{w.Slot} · {w.Name}   ({w.Samples.Length} 点)").ToArray();
        _stored.IsEnabled = _bank.Length > 0;
        _stored.SelectedIndex = 0;
        _stored.SelectionChanged += (_,_) =>
        {
            ResetConfirm();
            Message("点“载入”编辑所选波形，当前草稿仍保留。");
        };
        var open = Button("LoadWave","载入",() => Switch(_bank[_stored.SelectedIndex]));
        open.IsEnabled = _bank.Length > 0;
        var add = Button("NewWave","新建",() => Switch(null));
        add.IsEnabled = _bank.Length < _maximum;
        var import = Button("ImportWave","导入 CSV…",() =>
        {
            if (choose?.Invoke() is not { } path) return;
            var values = WaveCsv.Read(path);
            _plot.Load(values);
            Message($"已完整导入 {values.Length} 点。请核对预览并应用到工程。");
        });
        var title = StudioUi.Text($"{role.Id}    /    {role.Driver.Domain.Title}" +
            (role.Link.Model == null ? "" : $"    ·    {role.Link.Model}"),16,StudioUi.Ink);
        var library = StudioUi.Stack(9,
            Row("*,auto",title,StudioUi.Tag($"已存 {_bank.Length} / {_maximum} 槽")),
            Row("auto,*,72,72,92",StudioUi.Text("工程波形"),_stored,open,add,_remove),
            Row("auto,70,auto,*,115",StudioUi.Text("编辑槽号"),_slot,StudioUi.Text("名称"),_name,import));
        var preview = StudioUi.Stack(6,Row("*,auto",
            Row("22,*",DesktopIcons.Create("scope",20),StudioUi.Text("单周期预览",16,StudioUi.Ink)),_summary),_plot,
            StudioUi.Text("横轴为相位，纵轴为归一化值。拖动绘制，方向键选点。绿色线段连接末点和首点。",13,StudioUi.Muted));
        var generator = StudioUi.Stack(8,Row("22,*",DesktopIcons.Create("branch",20),StudioUi.Text("生成周期",16,StudioUi.Ink)),
            Row("auto,*",StudioUi.Text("采样点数"),_count),
            Row("*,*,*",Button("WaveSine","正弦",() => Generate(0)),
                Button("WaveTriangle","三角",() => Generate(1)),Button("WavePulse","方波",() => Generate(2))));
        var point = StudioUi.Stack(8,Row("22,*",DesktopIcons.Create("inspection",20),StudioUi.Text("精确编辑",16,StudioUi.Ink)),
            Row("auto,*,85",StudioUi.Text("点序号"),_index,
                Button("ReadPoint","读取",() => _plot.Select(Integer(_index)))),
            Row("auto,*,85",StudioUi.Text("归一值"),_value,
                Button("WritePoint","写入",() =>
                {
                    if (!double.TryParse(_value.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double value))
                        throw new InvalidDataException("归一值需要填写 −1 至 1 之间的数值。");
                    _plot.Edit(Integer(_index),value);
                })));
        var content = StudioUi.Stack(10,StudioUi.Surface(library),StudioUi.Surface(preview),
            Row("*,*",StudioUi.Surface(generator),StudioUi.Surface(point)),
            StudioUi.Text("导入 UTF-8 CSV，每行一个值，或使用 index,value 表头和从 0 开始的连续序号。每周期 2 至 8192 点，不重复首点。",13,StudioUi.Muted));
        content.Padding = new(14,12);
        var body = new ScrollViewer { Name = "WaveBody", Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var info = new ScrollViewer { Name = "WaveReview", Height = 74, Visible = false,
            Content = _references, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _review = info;
        var footer = StudioUi.Surface(StudioUi.Stack(5,info,_status),12,StudioUi.Paper,false);
        Grid.SetRow(body,1);
        Grid.SetRow(footer,2);
        Content = new Border { BackgroundColor = StudioUi.Canvas, Child = new Grid { RowSpec = "auto,*,auto" }.Add(header,body,footer) };
        Content.Observe(Control.BoundsProperty,e =>
        {
            if (e.NewValue.Height == e.OldValue.Height) return;
            float height = e.NewValue.Height;
            _plot.Height = height < 570 ? Math.Clamp(height-326,146,224) : Math.Clamp(height-535,232,580);
        });
        _plot.Changed += Preview;
        _slot.Observe(TextBox.TextProperty,_ => Modified());
        _name.Observe(TextBox.TextProperty,_ => Modified());
        Load(_bank.FirstOrDefault(w => w.Slot == slot) ?? _bank.FirstOrDefault());
    }

    private readonly ScrollViewer _review;

    private void Message(string text,bool error = false)
    {
        _status.Text = text;
        _status.Foreground = error ? StudioUi.Danger : StudioUi.Body;
    }

    private void ResetConfirm()
    {
        _pending = null;
        _confirm.Visible = _review.Visible = false;
        _apply.Visible = true;
    }

    private void Confirm(string label,string details,Action command)
    {
        _pending = command;
        _references.Text = details;
        _confirm.Text = label;
        _confirm.Visible = _review.Visible = true;
        _apply.Visible = false;
        Message("请核对本次操作。修改波形可退出确认，取消可直接返回工程。");
    }

    private void Modified()
    {
        ResetConfirm();
        _dirty = true;
        Message("当前为编辑草稿。应用后可在工程中撤销。");
    }

    private static int Integer(TextBox box) =>
        int.TryParse(box.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int n) ? n :
            throw new InvalidDataException($"{box.AccessibleName} 应填写整数。");

    private void Switch(PeriodicWave? wave)
    {
        if (!_dirty) Load(wave);
        else Confirm("放弃并切换","当前草稿尚未应用，切换将舍弃本次输入。",() => Load(wave));
    }

    private void Load(PeriodicWave? wave)
    {
        _editing = wave;
        int slot = wave?.Slot ?? Enumerable.Range(1,_maximum).First(i => !_bank.Any(w => w.Slot == i));
        _slot.IsEnabled = wave == null;
        _slot.Text = slot.ToString(CultureInfo.InvariantCulture);
        _name.Text = wave?.Name ?? "三角波";
        _remove.IsEnabled = wave != null;
        if (wave != null)
        {
            _stored.SelectedIndex = Array.IndexOf(_bank,wave);
            _plot.Load(wave.Samples.AsSpan());
        }
        else
        {
            _count.Text = "64";
            Generate(1);
        }
        _dirty = false;
        ResetConfirm();
        var available = _role.Driver.Domain.Available(_role.Link).FirstOrDefault(p => p.WaveSlot && p.Input != null);
        Message(available == null ? "当前型号不支持选波。可管理工程波形，启用选波步骤前需更改型号。" :
            $"当前型号可选择槽 1 至 {available.Maximum}。槽 0 为内置正弦，工程波形不会写入真实设备。");
    }

    private void Generate(int type)
    {
        int count = Integer(_count);
        if (count is < 2 or > PeriodicWave.MaxSamples)
            throw new InvalidDataException($"生成点数限 2 至 {PeriodicWave.MaxSamples}。");
        double[] values = new double[count];
        for (int i=0;i<count;i++)
        {
            double t = i/(double)count;
            values[i] = type switch
            {
                0 => Math.Sin(Math.Tau*t),
                1 => 1 - 4*Math.Abs(t-Math.Floor(t+.25)-.25),
                _ => t < .5 ? 1 : -1
            };
        }
        if (_editing == null && _name.Text is "三角波" or "正弦波" or "方波")
            _name.Text = type switch { 0 => "正弦波", 1 => "三角波", _ => "方波" };
        _plot.Load(values);
    }

    private void Preview(bool modified)
    {
        _index.Text = _plot.Index.ToString(CultureInfo.InvariantCulture);
        _value.Text = VisualDesk.N(_plot.Points[_plot.Index]);
        if (!modified) return;
        Modified();
        var points = _plot.Points;
        _count.Text = points.Length.ToString(CultureInfo.InvariantCulture);
        double low = 1, high = -1;
        foreach (double p in points) { low = Math.Min(low,p); high = Math.Max(high,p); }
        _summary.Text = FormattableString.Invariant($"{points.Length} 点     最小 {low:G5}     最大 {high:G5}");
    }

    private string[] References(int slot) => DeviceSelection.References(_project,_role,slot)
        .Select(b => $"{b.Title} ({b.Id})").ToArray();

    private void Apply()
    {
        var wave = new PeriodicWave(Integer(_slot),_name.Text,[.._plot.Points]);
        if (wave.Slot > _maximum) throw new InvalidDataException($"此驱动最多支持 {_maximum} 个槽。");
        if (_editing == null && _bank.Any(w => w.Slot == wave.Slot))
            throw new InvalidDataException($"槽 {wave.Slot} 已使用。请先载入对应波形再编辑。");
        if (_editing != null && wave.Slot != _editing.Slot)
            throw new InvalidDataException("编辑已有波形时不能改变槽号。");
        if (_editing?.Digest == wave.Digest && _editing.Name == wave.Name) { _close(null); return; }
        void Save() => _close(_bank.Where(w => w.Slot != wave.Slot).Append(wave).OrderBy(w => w.Slot).ToArray());
        var refs = References(wave.Slot);
        if (_editing != null && refs.Length != 0)
        {
            static string Details(PeriodicWave w) => $"{w.Name} · {w.Samples.Length} 点 · {w.Digest[..12]}";
            Confirm("确认替换",$"槽 {wave.Slot}    {Details(_editing)} → {Details(wave)}\n" +
                $"影响 {refs.Length} 个步骤    " + string.Join("、",refs),Save);
        }
        else Save();
    }

    private void Remove()
    {
        if (_editing is not { } wave) return;
        var refs = References(wave.Slot);
        if (refs.Length != 0)
            throw new InvalidDataException($"槽 {wave.Slot} 仍被 {refs[0]} 等 {refs.Length} 个步骤引用，请先改绑。");
        Confirm("确认删除",$"从角色 {_role.Id} 删除槽 {wave.Slot} · {wave.Name} 和当前草稿。",
            () => _close(_bank.Where(w => w.Slot != wave.Slot).ToArray()));
    }
}
