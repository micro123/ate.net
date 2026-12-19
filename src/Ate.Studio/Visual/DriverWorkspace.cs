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

internal enum DriverFile { Open, Save, Pack }

internal sealed partial class DriverWorkspace
{
    private readonly TextBox _id = Field("驱动标识"), _version = Field("驱动版本"), _argument = Field("方法参数"),
        _baud = Field("波特率"), _timeout = Field("通信超时"), _watches = Field("监视表达式");
    private readonly ComboBox _contract = Select("设备接口", SimulationRuntime.Domains.Select(d => d.Title).ToArray()),
        _method = Select("调试方法"), _transport = Select("通信方式"), _fault = Select("模拟故障"),
        _end = Select("结束符", "LF", "CRLF"), _view = Select("显示方式", "脱敏", "模拟文本", "十六进制");
    private readonly TextBlock _signature = Hint(), _inputTitle = Hint(), _services = Hint(), _caption = Hint(),
        _status = Hint(), _log = Hint(), _traceTitle = Hint();
    private readonly Panel _settings = new() { Spacing = 8, Padding = new(0, 0, 18, 10) };
    private readonly Border _fields = new() { Visible = false };
    private Func<TestValue>? _readFields;
    private readonly ScriptEditor _editor = new() { Name = "DeviceScript", AccessibleName = "JavaScript 设备驱动" };
    private readonly List<Button> _idle = [];
    private readonly Button _run;
    private readonly Button _template = Command("恢复模板", "DriverTemplate"), _cancel = Command("取消", "StopMethod"),
        _step = Command("单步", "StepMethod"), _continue = Command("继续", "ResumeMethod");
    private readonly Dictionary<DeviceDomain, DriverDraft> _drafts = [];
    private readonly string _storage;
    private readonly IUiDispatcher _dispatcher;
    private readonly HashSet<int> _points = [];
    private DeviceDomain _domain = SimulationRuntime.Source;
    private string? _undo;
    private bool _loading;
    internal Control Content { get; }

    private static TextBlock Hint() => new() { Wrap = true, Foreground = Color.FromRgb(0x354D62) };
    private static TextBox Field(string label) => new() { Name = label, AccessibleName = label, Height = 32 };
    private static ComboBox Select(string label, params string[] values) =>
        new() { Name = label, AccessibleName = label, Height = 32, Items = values, SelectedIndex = values.Length == 0 ? -1 : 0 };
    private static Button Command(string text, string id) =>
        new() { Name = id, Text = text, Height = 33, Padding = new(11, 4) };
    private static T At<T>(T control, int row, int column = 0) where T : Control
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        return control;
    }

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

        var root = new Grid { RowSpec = "auto,*,auto", Margin = new(16, 12) };
        Content = new Grid().Add(root);
        var top = new Grid { ColumnSpec = "*,auto", Margin = new(0, 0, 0, 12) };
        var bar = new Panel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _run = ActionButton("执行方法", "RunMethod", () => Start(false));
        _run.NormalColor = _run.BorderColor = Color.FromRgb(0x096397);
        _run.HoverColor = Color.FromRgb(0x0F74AB);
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
            _log.Text = string.Join("\n", _domain.Contract.Methods.Select(m => "✓    " + DriverDraft.Signature(m)));
            Status($"静态检查通过    {_domain.Contract.Methods.Count} 个方法    执行时核对返回类型和通信结果");
        }), ActionButton("打包…", "PackDriver", () =>
        {
            var package = DriverPackage.Create(Snapshot().Check());
            if (choose(DriverFile.Pack, package.Driver.Id + "-" + package.Driver.Version) is not { } path) return;
            package.Save(path);
            Status("已生成 " + Path.GetFileName(path) + "    请在「设备扩展管理」安装并授权。");
        }), ActionButton("验证连接", "ConnectDriver", () => Start(true)), _run, _cancel);
        top.Add(new TextBlock { Text = "驱动开发", FontSize = 23 }, At(bar, 0, 1));
        root.Add(top);

        var main = new Grid { ColumnSpec = "276,*" };
        root.Add(At(main, 1));
        main.Add(new ScrollViewer { Content = _settings });
        void Group(string name) => _settings.Add(new TextBlock { Text = name, FontSize = 16,
            Margin = new(0, 4, 0, 2), Foreground = Color.FromRgb(0x0B6284) });
        void Row(string label, Control field, TextBlock? title = null)
        {
            var row = new Grid { ColumnSpec = "88,*" };
            title ??= Hint();
            title.Text = label;
            title.Margin = new(0, 6, 0, 0);
            row.Add(title, At(field, 0, 1));
            _settings.Add(row);
        }
        Group("设备接口");
        Row("模拟设备", _contract);
        Row("驱动标识", _id);
        Row("版本", _version);
        Group("方法调试");
        _settings.Add(_method, _signature);
        Row("设定值", _argument, _inputTitle);
        _settings.Add(_fields);
        Row("监视", _watches);
        _watches.ToolTipText = "多个变量或表达式用逗号分隔。单击行号或按 F9 设置断点。";
        Group("通信与故障");
        Row("传输", _transport);
        Row("波特率", _baud);
        Row("结束符", _end);
        Row("超时 (ms)", _timeout);
        Row("模拟故障", _fault);
        Group("可用服务");
        _settings.Add(_services);
        var work = new Grid { RowSpec = "auto,*,auto,118", Margin = new(8, 0, 0, 0) };
        var fileHeader = new Grid { ColumnSpec = "*,auto", Margin = new(0, 0, 0, 5) };
        _caption.FontSize = 16;
        _caption.Margin = new(0, 5, 0, 0);
        var editorBar = new Panel { Orientation = Orientation.Horizontal, Spacing = 5 };
        editorBar.Add(ActionButton("断点 F9", "ToggleDriverPoint", () => Toggle(_editor.ActiveLine)), _template);
        fileHeader.Add(_caption, At(editorBar, 0, 1));
        var traceBar = new Grid { ColumnSpec = "*,auto", Margin = new(0, 7, 0, 5) };
        var commands = new Panel { Orientation = Orientation.Horizontal, Spacing = 5 };
        _view.Width = 119;
        _view.ToolTipText = "仅本次显示模拟通信帧，结束后恢复脱敏。原始帧不写入归档。";
        commands.Add(_step, _continue, _view);
        _traceTitle.FontSize = 16;
        _traceTitle.Margin = new(0, 5);
        traceBar.Add(_traceTitle, At(commands, 0, 1));
        _log.Name = "MethodTrace";
        _log.Margin = new(10, 6);
        work.Add(fileHeader, At(new ScrollViewer { Content = _editor, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto }, 1),
            At(traceBar, 2), At(new Border { BackgroundColor = Color.FromRgb(0xE9F2F8), Child = new ScrollViewer { Content = _log } }, 3));
        main.Add(At(work, 0, 1));
        _status.Name = "MethodStatus";
        _status.Margin = new(0, 9, 0, 0);
        root.Add(At(_status, 2));

        _contract.SelectionChanged += (_, _) => Switch();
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

    private DevicePrimitive Selected => _domain.Primitives[_method.SelectedIndex];

    private void Switch()
    {
        int index = _contract.SelectedIndex;
        if (_loading || index < 0 || Busy) return;
        var next = SimulationRuntime.Domains[index];
        if (next == _domain) return;
        try
        {
            _drafts[_domain] = Snapshot();
            Load(_drafts.TryGetValue(next, out var saved) ? saved : DriverDraft.New(next));
        }
        catch (Exception error)
        {
            _dispatcher.TryPost(() => _contract.SelectedIndex = Array.IndexOf(SimulationRuntime.Domains, _domain));
            Status(error.Message, false);
        }
    }

    internal static string Fault(string value) => value switch
    {
        "none" => "正常", "identity" => "身份不符", "late" => "延迟 500 ms",
        "disconnect" => "测量断连", "malformed" => "无效读数", "stuckon" => "拒绝关闭",
        "lostenable" => "开启后断连", "crc" or "checksum" => "校验错误", "short" => "帧截断",
        "length" => "长度不符", "address" => "地址不符", "transaction" => "事务号不符", _ => value
    };

    internal void Load(DriverDraft draft)
    {
        _loading = true;
        try
        {
            _domain = draft.Domain;
            int index = Array.IndexOf(SimulationRuntime.Domains, _domain);
            if (_contract.SelectedIndex != index) _contract.SelectedIndex = index;
            _id.Text = draft.Id;
            _version.Text = draft.Release;
            _method.Items = _domain.Primitives.Select(p => p.Title + "    " + p.Method.Name).ToArray();
            _method.SelectedIndex = Array.IndexOf(_domain.Primitives, draft.Primitive);
            _transport.Items = _domain.Transports.Select(VisualDesk.TransportTitle).ToArray();
            _transport.SelectedIndex = Array.IndexOf(_domain.Transports, draft.Link.Transport);
            _fault.Items = _domain.Faults.Select(Fault).ToArray();
            _fault.SelectedIndex = Array.IndexOf(_domain.Faults, draft.Link.Fault);
            _timeout.Text = draft.Link.TimeoutMs.ToString(CultureInfo.InvariantCulture);
            _baud.Text = draft.Link.Baud.ToString(CultureInfo.InvariantCulture);
            _end.SelectedIndex = draft.Link.Terminator == "crlf" ? 1 : 0;
            _editor.Text = draft.Source;
            _undo = null;
            _points.Clear();
            _watches.Text = "";
            _view.SelectedIndex = 0;
            _traceTitle.Text = "调试与通信";
            _services.Text = DriverDraft.ServiceHelp(_domain);
            _caption.Text = draft.Entry + "    /    " + _domain.Service!.Alias + "    v" + _domain.Service.Contract.Version;
            _log.Text = "单击行号设置断点。按 Ctrl+空格查看服务和方法签名。\n每次调试使用独立模拟仪器，调用结束后验证关断并断开。";
            Status("仅限仿真    执行方法或验证连接前，请核对脚本来源。");
            UpdateMethod(draft.Input, draft.Settings);
        }
        finally { _loading = false; }
        Refresh();
    }

    private void UpdateMethod(double input, TestValue? settings = null)
    {
        _signature.Text = DriverDraft.Signature(Selected.Method);
        _argument.Parent!.Visible = Selected.Input != null;
        _argument.Text = input.ToString("R", CultureInfo.InvariantCulture);
        _inputTitle.Text = "设定 (" + Selected.Unit + ")";
        _argument.ToolTipText = $"{Selected.Minimum} 至 {Selected.Maximum} {Selected.Unit}";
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
            _end.SelectedIndex == 0 ? "lf" : "crlf", _domain.Faults[_fault.SelectedIndex]);
        return new(_domain.ReaderVersion - 1, _id.Text, _version.Text, _domain.Contract.Identity, link, _editor.Text, Selected.Method.Name,
            Selected.Input == null ? 0 : VisualDesk.Number(_argument)) { Settings = _readFields?.Invoke() };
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
        _end.Parent!.Visible = _domain.Service != TemperatureProbe.Requirement;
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
