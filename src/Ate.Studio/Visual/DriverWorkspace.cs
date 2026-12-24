using System.Globalization;
using Ate.Devices;
using Ate.Extensions;
using Ate.Scripts;
using Ate.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.TestEngine;

namespace Ate.Views;

internal enum DriverFile { Open, Save, Pack, ImportType, ExportType }

internal sealed partial class DriverWorkspace
{
    private readonly TextBox _id = Field("驱动标识"), _version = Field("驱动版本"), _argument = Field("方法参数"),
        _baud = Field("波特率"), _timeout = Field("通信超时"), _watches = Field("监视表达式");
    private readonly ComboBox _contract = Select("设备接口", SimulationRuntime.ScriptDomains.Select(d => d.Title).ToArray()),
        _model = Select("设备型号"), _option = Select("参数选项"),
        _method = Select("调试方法"), _transport = Select("通信方式"), _fault = Select("模拟故障"),
        _end = Select("结束符", "LF", "CRLF"), _view = Select("显示方式", "脱敏", "模拟文本", "十六进制");
    private readonly TextBlock _signature = Hint(), _inputTitle = Hint(), _services = Hint(), _caption = Hint(),
        _status = Hint(), _log = Hint(), _traceTitle = Hint();
    private readonly Panel _settings = new() {Spacing=8};
    private readonly CheckBox _leases = new() { Name = "RequestLeases", AccessibleName = "打包时申请分时", Width = 24 };
    private readonly Border _fields = new() { Visible = false };
    private Func<TestValue>? _readFields;
    private readonly ScriptEditor _editor = new() { Name = "DeviceScript", AccessibleName = "JavaScript 设备驱动" };
    private readonly List<Button> _idle = [];
    private readonly Button _run;
    private readonly Button _template = Command("恢复模板", "DriverTemplate"), _cancel = Command("取消", "StopMethod"),
        _step = Command("单步", "StepMethod"), _continue = Command("继续", "ResumeMethod");
    private readonly Dictionary<DeviceDomain, DriverDraft> _drafts = [];
    private readonly List<DeviceDomain> _interfaces = [..SimulationRuntime.ScriptDomains];
    private readonly Border _typeEditor = new() { Visible = false, BackgroundColor = StudioUi.Canvas };
    private readonly string _storage;
    private readonly IUiDispatcher _dispatcher;
    private readonly HashSet<int> _points = [];
    private DeviceDomain _domain = SimulationRuntime.Source;
    private DevicePrimitive[] _available = [];
    private string? _undo;
    private bool _loading;
    internal StudioToolWindow Shell { get; }
    internal Control Content => Shell.Root;

    private static TextBlock Hint() => new() { Wrap = true, Foreground = Color.FromRgb(0x354D62) };
    private static TextBox Field(string label) => new() { Name = label, AccessibleName = label, Height = 32 };
    private static ComboBox Select(string label, params string[] values) =>
        new() { Name = label, AccessibleName = label, Height = 32, Items = values, SelectedIndex = values.Length == 0 ? -1 : 0 };
    private static Button Command(string text,string id) => StudioUi.Tool(id,text,id=="RunMethod");
    internal DriverWorkspace(string storage, IUiDispatcher dispatcher, Func<DriverFile, string, string?> choose)
    {
        _storage = storage;
        _dispatcher = dispatcher;
        Button ActionButton(string text, string name, Action action)
        {
            var button = Command(text, name);
            button.Click += (_, _) => Guard(action);
            _idle.Add(button);
            return button;
        }

        var bar=StudioUi.Bar(7);
        _run=ActionButton("执行方法","RunMethod",()=>Start(false));
        bar.Add(ActionButton("打开…", "OpenDriver", () =>
        {
            if (choose(DriverFile.Open, "") is not { } file) return;
            Load(DriverDraft.Open(RunPackage.ReadSnapshot(file, 512 * 1024, default)));
        }), ActionButton("另存…", "SaveDriver", () =>
        {
            var draft = Snapshot();
            if (choose(DriverFile.Save, draft.Id) is not { } path) return;
            draft.Save(path);
            Status("已保存草稿    " + Path.GetFileName(path));
        }), ActionButton("检查", "CheckDriver", () =>
        {
            var draft = Snapshot();
            draft.Check();
            _log.Text = string.Join("\n", _available.Select(m => "✓    " + DriverDraft.Signature(m.Method)));
            Status($"静态检查通过    当前可用 {_available.Length} 个方法    执行时核对返回类型和通信结果");
        }), ActionButton("打包…", "PackDriver", () =>
        {
            var package = DriverPackage.Create(Snapshot().Check(), _leases.IsChecked);
            if (choose(DriverFile.Pack, package.Driver.Id + "-" + package.Driver.Version) is not { } path) return;
            package.Save(path);
            Status("已生成 " + Path.GetFileName(path) + "    请在「设备扩展管理」安装并授权。");
        }), ActionButton("验证连接", "ConnectDriver", () => Start(true)), _run, _cancel);
        void Row(string label,Control field,TextBlock? title=null) => StudioUi.Field(_settings,label,field,title);
        StudioUi.Section(_settings,"instrument","设备接口");
        Row("模拟设备", _contract);
        _settings.Add(StudioUi.Columns("*,*",
            ActionButton("定义类型", "DefineType", () => EditType(choose)),
            ActionButton("导入类型", "ImportType", () =>
            {
                if (choose(DriverFile.ImportType, "") is not { } file) return;
                var spec = LineDefinition.Import(RunPackage.ReadSnapshot(file, LineDefinition.MaxBytes, default));
                EditType(choose, spec);
            })));
        Row("驱动标识", _id);
        Row("版本", _version);
        _settings.Add(StudioUi.Columns("28,*", _leases, StudioUi.Text("打包时申请分时",14,StudioUi.Body)));
        _leases.ToolTipText = "仅供生成的读写寄存器驱动。每个可写字段须有唯一回读方法，安装后需单独核准。";
        StudioUi.Section(_settings,"into","方法调试");
        Row("型号", _model);
        _signature.FontSize=13;
        _signature.Foreground=StudioUi.Accent;
        _settings.Add(_method,StudioUi.Surface(_signature,8,StudioUi.Tint,false));
        Row("设定值", _argument, _inputTitle);
        Row("可选值", _option);
        _settings.Add(_fields);
        Row("监视", _watches);
        _watches.ToolTipText = "多个变量或表达式用逗号分隔。单击行号或按 F9 设置断点。";
        StudioUi.Section(_settings,"remote","通信与故障");
        Row("传输", _transport);
        Row("波特率", _baud);
        Row("结束符", _end);
        Row("超时 (ms)", _timeout);
        Row("模拟故障", _fault);
        StudioUi.Section(_settings,"library","可用服务");
        _services.FontSize=13;
        _settings.Add(_services);
        var agent=ActionButton("Agent 协作…","DriverCollaboration",Review);
        var editorBar=StudioUi.Bar(6,agent,ActionButton("断点 F9","ToggleDriverPoint",()=>Toggle(_editor.ActiveLine)),_template);
        _caption.FontSize=15;
        _caption.Foreground=StudioUi.Ink;
        _caption.VerticalAlignment=Alignment.Center;
        _caption.Observe(Control.BoundsProperty, e =>
        {
            if (e.NewValue.Width != e.OldValue.Width) UpdateCaption();
        });
        var commands=StudioUi.Bar(6);
        _view.Width = 119;
        _view.ToolTipText = "仅本次显示模拟通信帧，结束后恢复脱敏。原始帧不写入归档。";
        commands.Add(_step, _continue, _view);
        _traceTitle.FontSize = 16;
        _traceTitle.Foreground=StudioUi.Ink;
        _traceTitle.VerticalAlignment=Alignment.Center;
        _log.Name="MethodTrace";
        _status.Name="MethodStatus";
        var editor=new ScrollViewer {Content=_editor,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        var root=StudioUi.Workbench(bar,_settings,_caption,editorBar,editor,_traceTitle,commands,_log,_status);
        Shell=StudioUi.ToolWindow("scripts","驱动开发",new Grid().Add(root,_review,_typeEditor));
        _editor.DocumentChanged += InvalidateShare;
        foreach (var box in new[] { _id, _version, _argument, _baud, _timeout })
            box.Observe(TextBox.TextProperty, _ => InvalidateShare());
        foreach (var combo in new[] { _method, _option, _fault, _transport, _end })
            combo.SelectionChanged += (_,_) => InvalidateShare();
        _contract.SelectionChanged += (_, _) => Switch();
        _model.SelectionChanged += (_, _) =>
        {
            if (_loading || _model.SelectedIndex < 0) return;
            InvalidateShare();
            _loading = true;
            try
            {
                PopulateMethods(_domain.DefaultLink with { Model = Model }, Selected.Method.Name);
                UpdateMethod(Selected.Default);
                _log.Text = $"当前型号 {Model}    可用 {_available.Length} 个方法。上次试跑结果已清除。";
                Status($"已切换至 {Model}，试跑参数已重置为当前型号初值。");
            }
            finally { _loading = false; }
        };
        _method.SelectionChanged += (_, _) =>
        {
            if (!_loading && _method.SelectedIndex >= 0) UpdateMethod(Selected.Default);
        };
        _transport.SelectionChanged += (_, _) => { if (!_loading) Refresh(); };
        _idle.Add(_template);
        _template.Click += (_, _) =>
        {
            if (_undo == null) { _undo = _editor.Text; _editor.Text = DriverDraft.New(_domain).Source; }
            else { _editor.Text = _undo; _undo = null; }
            _points.Clear();
            Refresh();
        };
        _editor.BreakpointRequested += Toggle;
        _editor.EditorMessage += message => Status(message, false);
        _editor.CompletionRequested += () => _log.Text = _services.Text + "\n" + _signature.Text;
        _step.Click += (_, _) => Resume(DebugAction.Over);
        _continue.Click += (_, _) => Resume(DebugAction.Resume);
        _cancel.Click += (_, _) => { _stop?.Cancel(); Status("正在取消，等待受信清理和通信退场…"); };
        Load(DriverDraft.New(_domain));
    }

    private string? Model => _domain.Family?.Models[_model.SelectedIndex].Id;
    private DevicePrimitive Selected => _available[_method.SelectedIndex];

    private void PopulateMethods(SimulationLink link, string method)
    {
        _available = _domain.Available(link);
        _method.Items = _available.Select(p => p.Title + "    " + p.Method.Name).ToArray();
        _method.SelectedIndex = Math.Max(0, Array.FindIndex(_available, p => p.Method.Name == method));
    }

    private void Switch()
    {
        int index = _contract.SelectedIndex;
        if (_loading || index < 0 || Busy) return;
        var next = _interfaces[index];
        if (next == _domain) return;
        try
        {
            _drafts[_domain] = Snapshot();
            Load(_drafts.TryGetValue(next, out var saved) ? saved : DriverDraft.New(next));
        }
        catch (Exception error)
        {
            _dispatcher.TryPost(() => _contract.SelectedIndex = _interfaces.IndexOf(_domain));
            Status(error.Message, false);
        }
    }

    internal static string Fault(string value) => value switch
    {
        "none" => "正常", "identity" => "身份不符", "late" => "延迟 500 ms",
        "disconnect" => "测量断连", "malformed" => "无效读数", "stuckon" => "拒绝关闭",
        "lostenable" => "开启后断连", "crc" or "checksum" => "校验错误", "short" => "帧截断",
        "length" => "长度不符", "address" => "地址不符", "transaction" => "事务号不符",
        "restore" => "拒绝交接恢复", _ => value
    };

    internal void Load(DriverDraft draft)
    {
        StopSharing();
        _loading = true;
        try
        {
            var domain = draft.Domain;
            int index = _interfaces.FindIndex(item => item == domain ||
                domain.Definition != null && item.Definition == domain.Definition);
            if (index < 0)
            {
                index = _interfaces.Count;
                _interfaces.Add(domain);
                _contract.Items = _interfaces.Select(d => d.Definition == null ? d.Title :
                    d.Title + " · v" + d.Contract.Identity.Version).ToArray();
            }
            _domain = _interfaces[index];
            _leases.IsChecked = false;
            _leases.IsEnabled = domain.Definition != null;
            if (_contract.SelectedIndex != index) _contract.SelectedIndex = index;
            _id.Text = draft.Id;
            _version.Text = draft.Release;
            _model.Parent!.Visible = _domain.Family != null;
            _model.Items = _domain.Family?.Models.Select(m => $"{m.Title} · {m.Id}").ToArray() ?? [];
            _model.SelectedIndex = _domain.Family is { } family ? family.Models.IndexOf(family.Resolve(draft.Link.Model)) : -1;
            PopulateMethods(draft.Link, draft.Method);
            _transport.Items = _domain.Transports.Select(VisualDesk.TransportTitle).ToArray();
            _transport.SelectedIndex = Array.IndexOf(_domain.Transports, draft.Link.Transport);
            _fault.Items = _domain.Faults.Select(Fault).ToArray();
            _fault.SelectedIndex = Array.IndexOf(_domain.Faults, draft.Link.Fault);
            _timeout.Text = draft.Link.TimeoutMs.ToString(CultureInfo.InvariantCulture);
            _baud.Text = draft.Link.Baud.ToString(CultureInfo.InvariantCulture);
            _end.Items = domain.Definition == null ? ["LF", "CRLF"] : ["LF"];
            _end.SelectedIndex = draft.Link.Terminator == "crlf" ? 1 : 0;
            _end.IsEnabled = domain.Definition == null;
            _editor.Text = draft.Source;
            _undo = null;
            _points.Clear();
            _watches.Text = "";
            _view.SelectedIndex = 0;
            _traceTitle.Text = "调试与通信";
            _services.Text = DriverDraft.ServiceHelp(_domain);
            _caption.ToolTipText = draft.Entry + "    /    " + _domain.Service!.Alias + "    v" + _domain.Service.Contract.Version;
            UpdateCaption();
            _log.Text = "单击行号设置断点。按 Ctrl+空格查看服务和方法签名。\n每次调试使用独立模拟仪器，调用结束后验证关断并断开。";
            Status("执行方法或验证连接前，请核对脚本来源。");
            UpdateMethod(draft.Input, draft.Settings);
        }
        finally { _loading = false; }
        Refresh();
    }

    private void UpdateCaption()
    {
        var name = SimulationRuntime.Template(_domain) + ".js";
        _caption.Text = _caption.Bounds.Width is > 0 and < 320 ? name : _caption.ToolTipText ?? name;
    }

    private void UpdateMethod(double input, TestValue? settings = null)
    {
        _signature.Text = DriverDraft.Signature(Selected.Method);
        _argument.Parent!.Visible = Selected.Input != null && Selected.Options == null;
        _option.Parent!.Visible = Selected.Input != null && Selected.Options != null;
        if (Selected.Options is { } choices && Selected.Input != null)
        {
            _option.Items = choices.Select(o => FormattableString.Invariant($"{o.Title} · {o.Value}")).ToArray();
            _option.SelectedIndex = Array.FindIndex(choices, o => o.Value == input);
        }
        _argument.Text = input.ToString("R", CultureInfo.InvariantCulture);
        _inputTitle.Text = "设定 (" + Selected.Unit + ")";
        _argument.ToolTipText = $"{Selected.Minimum} 至 {Selected.Maximum} {Selected.Unit}";
        if (_domain.Definition != null && Selected.Input != null)
            _signature.Text += Selected.WaveSlot ? $"\n槽号 0 至 {Selected.Maximum} · 只验证协议映射" :
                Selected.Options == null ? "\n" + _argument.ToolTipText : $"\n可选 {Selected.Options.Length} 档";
        _fields.Visible = Selected.Form != null;
        _readFields = null;
        _fields.Child = null;
        if (Selected.Form is { } form)
        {
            var group = new Panel { Spacing = 6 };
            _readFields = DeviceParameterEditor.Add(group, form, settings ?? form.Default);
            _fields.Child = group;
        }
    }

    internal DriverDraft Snapshot()
    {
        static int Number(TextBox field) => int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value : throw new InvalidDataException(field.AccessibleName + "应为整数。");
        var transport = _domain.Transports[_transport.SelectedIndex];
        var link = new SimulationLink(transport, Number(_timeout), Number(_baud),
            _end.SelectedIndex == 0 ? "lf" : "crlf", _domain.Faults[_fault.SelectedIndex]) { Model = Model };
        double input = Selected.Input == null ? 0 : Selected.Options == null ? VisualDesk.Number(_argument) :
            _option.SelectedIndex < 0 ? throw new InvalidDataException("请选择当前型号的有效档位。") : Selected.Options[_option.SelectedIndex].Value;
        return new(_domain.ReaderVersion - 1, _id.Text, _version.Text, _domain.Contract.Identity, link, _editor.Text, Selected.Method.Name,
            input)
            { Settings = _readFields?.Invoke(), Definition = _domain.Definition };
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception error) { Status(error.Message, false); }
    }

    private void Status(string text, bool ok = true)
    {
        _status.Text = text[..Math.Min(190, text.Length)];
        _status.Foreground = Color.FromRgb(ok ? 0x11644Cu : 0x9D2724u);
    }

    private void Refresh()
    {
        _baud.Parent!.Visible = _domain.Transports[_transport.SelectedIndex] == "uart";
        _end.Parent!.Visible = _domain.Definition != null || _domain.Service != TemperatureProbe.Requirement;
        _settings.IsEnabled = _view.IsEnabled = !Busy;
        foreach (var button in _idle) button.IsEnabled = !Busy;
        _run.Foreground = Busy ? Color.FromRgb(0x425A72) : Color.White;
        _editor.IsReadOnly = Busy;
        _editor.ShowBreakpoints(_line, _points.Order().ToArray());
        _template.Text = _undo == null ? "恢复模板" : "撤销恢复";
        _cancel.IsEnabled = Busy;
        _step.IsEnabled = _continue.IsEnabled = Paused;
    }
}
