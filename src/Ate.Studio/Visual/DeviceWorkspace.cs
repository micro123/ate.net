using System.Globalization;
using Ate.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Rendering;

namespace Ate.Views;

internal sealed class DeviceWorkspace
{
    private readonly TextBox _name = Field("设备名"), _port = Field("回环端口"), _baud = Field("波特率"),
        _timeout = Field("超时毫秒"), _voltage = Field("设定电压"), _tolerance = Field("容差");
    private readonly ComboBox _station = Select("工位", "工位 A", "工位 B"), _driver = Select("驱动", "JavaScript", "C#"),
        _transport = Select("通信方式", "TCP 回环", "虚拟 UART"), _end = Select("结束符", "LF", "CRLF");
    private readonly ScriptEditor _editor = new() { Name = "DriverSource", AccessibleName = "电压源脚本" };
    private readonly TextBlock _status = new() { Name = "BenchStatus", FontSize = 16, Wrap = true };
    private readonly TextBlock _log = new() { Name = "BenchTrace", Wrap = true, Margin = new(10, 6) };
    private readonly TextBlock _route = new() { FontSize = 15, Wrap = true };
    private readonly TextBlock _managed = new() { Text = "使用内置 C# 驱动。切回 JavaScript 可继续编辑脚本。", Margin = new(16), Wrap = true };
    private readonly Button _cancel = Command("取消", "CancelBench");
    private readonly Button _report = Command("打开报告", "BenchReport");
    internal string? LastReport { get; private set; }
    private readonly Button _template = Command("恢复模板", "ResetDriver");
    private readonly ScrollViewer _code;
    private readonly Panel _settings = new() { Spacing = 9, Margin = new(0, 0, 20, 0) };
    private readonly List<Button> _commands = [];
    private readonly IUiDispatcher _dispatcher;
    private readonly string _storage;
    private CancellationTokenSource? _stop;
    private string? _draftBeforeReset;
    internal bool Busy => _stop != null;
    internal Control Content { get; }

    private static TextBox Field(string label) => new() { AccessibleName = label, Height = 32 };
    private static ComboBox Select(string label, params string[] items) =>
        new() { AccessibleName = label, Items = items, SelectedIndex = 0, Height = 32 };
    private static Button Command(string text, string id) => new() { Name = id, Text = text, Padding = new(14, 7) };
    private static T At<T>(T control, int row, int column = 0) where T : Control
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        return control;
    }

    internal DeviceWorkspace(string storage, IUiDispatcher dispatcher, Func<bool, string?> choose)
    {
        _storage = storage;
        _dispatcher = dispatcher;
        var body = new Grid { RowSpec = "auto,auto,*,auto", Margin = new(20, 14) };
        var header = new Grid { ColumnSpec = "*,auto" };
        var top = new Panel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var open = Command("打开配置…", "OpenBench");
        var save = Command("另存配置…", "SaveBench");
        var connect = Command("验证连接", "ConnectBench");
        var run = Command("运行测试", "RunBench");
        _cancel.IsEnabled = false;
        _commands.AddRange([open, save, connect, run]);
        top.Add(open, save, connect, run, _cancel);
        header.Add(new TextBlock { Text = "设备与通信", FontSize = 24 }, At(top, 0, 1));
        body.Add(header);
        _route.Margin = new(0, 10, 0, 16);
        _route.Foreground = Color.FromRgb(0x165B87);
        body.Add(At(_route, 1));
        var main = new Grid { ColumnSpec = "312,*" };
        body.Add(At(main, 2));
        main.Add(new ScrollViewer { Content = _settings });
        void Row(string label, Control control)
        {
            var row = new Grid { ColumnSpec = "106,*" };
            row.Add(new TextBlock { Text = label, Margin = new(0, 6) }, At(control, 0, 1));
            _settings.Add(row);
        }
        void Section(string text) => _settings.Add(new TextBlock { Text = text, FontSize = 17, Margin = new(0, 5, 0, 1) });
        Section("直流电源");
        Row("设备名", _name);
        Row("绑定工位", _station);
        Row("驱动", _driver);
        Section("SCPI 通信");
        Row("传输", _transport);
        Row("回环端口", _port);
        Row("波特率", _baud);
        Row("结束符", _end);
        Row("超时 (ms)", _timeout);
        Section("电压精度测试");
        Row("设定值 (V)", _voltage);
        Row("容差 (V)", _tolerance);
        _settings.Add(new TextBlock { Text = "仅使用本机模拟仪器。端口 0 自动分配，虚拟串口不模拟物理时序。", Wrap = true, Margin = new(0, 6) });
        var right = new Grid { RowSpec = "auto,*,auto,124", Margin = new(8, 0, 0, 0) };
        var editorTitle = new Grid { ColumnSpec = "*,auto", Margin = new(0, 0, 0, 6) };
        editorTitle.Add(new TextBlock { Text = "电压源驱动", FontSize = 17, Margin = new(0, 5) }, At(_template, 0, 1));
        _code = new ScrollViewer { Content = _editor, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        right.Add(editorTitle, At(_code, 1), At(_managed, 1),
            At(new TextBlock { Text = "通信记录", FontSize = 17, Margin = new(0, 10, 0, 5) }, 2),
            At(new Border { BackgroundColor = Color.FromRgb(0xEAF1F7), Child = new ScrollViewer { Content = _log } }, 3));
        main.Add(At(right, 0, 1));
        _status.Margin = new(0, 12, 0, 0);
        var footer = new Grid { ColumnSpec = "*,auto" };
        _report.Margin = new(8, 6, 0, 0);
        _report.Click += (_, _) => Guard(() =>
        {
            if (LastReport != null)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(LastReport) { UseShellExecute = true })?.Dispose();
        });
        footer.Add(_status, At(_report, 0, 1));
        body.Add(At(footer, 3));
        var frame = new Grid();
        frame.Add(body);
        Content = frame;
        _driver.SelectionChanged += (_, _) => Refresh();
        _transport.SelectionChanged += (_, _) => Refresh();
        _station.SelectionChanged += (_, _) => Refresh();
        _template.Click += (_, _) =>
        {
            if (_draftBeforeReset == null) { _draftBeforeReset = _editor.Text; _editor.Text = BuiltInDriver.Read("source"); }
            else { _editor.Text = _draftBeforeReset; _draftBeforeReset = null; }
            Refresh();
        };
        open.Click += (_, _) => Guard(() =>
        {
            if (choose(false) is { } path) Load(BenchSettings.Open(RunPackage.ReadSnapshot(path, 512 * 1024, default)));
        });
        save.Click += (_, _) => Guard(() =>
        {
            var bytes = Snapshot().Save();
            if (choose(true) is not { } path) return;
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            output.Write(bytes);
            Status("已另存为 " + Path.GetFileName(path));
        });
        connect.Click += (_, _) => Guard(() => Start(true));
        run.Click += (_, _) => Guard(() => Start(false));
        _cancel.Click += (_, _) => { _stop?.Cancel(); Status("正在等待通信操作结束…"); };
        Load(BenchSettings.Default());
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { Status(e.Message, false); }
    }

    private void Refresh()
    {
        bool js = _driver.SelectedIndex == 0, tcp = _transport.SelectedIndex == 0;
        _port.IsEnabled = tcp;
        _baud.IsEnabled = !tcp;
        _port.Visible = tcp;
        _baud.Visible = !tcp;
        _port.Parent!.Visible = tcp;
        _baud.Parent!.Visible = !tcp;
        _code.Visible = _template.Visible = js;
        _managed.Visible = !js;
        _template.Text = _draftBeforeReset == null ? "恢复模板" : "撤销恢复";
        _route.Text = $"工位 {(_station.SelectedIndex == 0 ? "A" : "B")}   /   source   /   VoltageSource v1   /   {(js ? "JavaScript" : "C#")}   /   SCPI   /   {(tcp ? "TCP 回环" : "虚拟 UART")}";
        _settings.IsEnabled = _template.IsEnabled = !Busy;
        _editor.IsReadOnly = Busy;
        _cancel.IsEnabled = Busy;
        _report.IsEnabled = !Busy && LastReport != null;
        foreach (var command in _commands) command.IsEnabled = !Busy;
    }

    internal void Load(BenchSettings settings)
    {
        settings.Validate();
        _name.Text = settings.Device;
        _station.SelectedIndex = settings.Station == "A" ? 0 : 1;
        _driver.SelectedIndex = settings.Driver == "JavaScript" ? 0 : 1;
        _transport.SelectedIndex = settings.Transport == "tcp" ? 0 : 1;
        _port.Text = settings.Port.ToString(CultureInfo.InvariantCulture);
        _baud.Text = settings.Baud.ToString(CultureInfo.InvariantCulture);
        _timeout.Text = settings.TimeoutMs.ToString(CultureInfo.InvariantCulture);
        _end.SelectedIndex = settings.Terminator == "lf" ? 0 : 1;
        _voltage.Text = settings.Voltage.ToString("R", CultureInfo.InvariantCulture);
        _tolerance.Text = settings.Tolerance.ToString("R", CultureInfo.InvariantCulture);
        _editor.Text = settings.Source;
        _draftBeforeReset = null;
        LastReport = null;
        _log.Text = "运行后可查看每个步骤的发送与应答状态。";
        Status("请核对脚本来源，运行测试会执行当前驱动。");
        Refresh();
    }

    internal BenchSettings Snapshot()
    {
        int Integer(TextBox field) => int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int result)
            ? result : throw new InvalidDataException(field.AccessibleName + "需要整数。");
        double Number(TextBox field) => double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double result)
            ? result : throw new InvalidDataException(field.AccessibleName + "需要有效数值。");
        return new(1, _name.Text, _station.SelectedIndex == 0 ? "A" : "B", _driver.SelectedIndex == 0 ? "JavaScript" : "C#",
            _transport.SelectedIndex == 0 ? "tcp" : "uart",
            !_port.Visible && (!int.TryParse(_port.Text, out int port) || port is < 1024 or > 65535) ? 0 : Integer(_port),
            !_baud.Visible && (!int.TryParse(_baud.Text, out int baud) || baud is < 1 or > 4000000) ? 115200 : Integer(_baud),
            _end.SelectedIndex == 0 ? "lf" : "crlf",
            Integer(_timeout), Number(_voltage), Number(_tolerance), _editor.Text);
    }

    private void Status(string text, bool ok = true)
    {
        _status.Text = text.Length > 200 ? text[..200] : text;
        _status.Foreground = Color.FromRgb(ok ? 0x11644Cu : 0xA82B26u);
    }

    internal void Start(bool connectOnly)
    {
        if (Busy) return;
        var snapshot = Snapshot();
        snapshot.Validate();
        var stop = _stop = new CancellationTokenSource();
        LastReport = null;
        Refresh();
        _log.Text = "";
        Status(connectOnly ? "正在验证驱动和连接…" : "正在执行电压精度测试…");
        _ = Task.Run(async () =>
        {
            BenchReport report;
            try { report = await snapshot.RunAsync(_storage, connectOnly, stop.Token); }
            catch (OperationCanceledException) { report = new(false, "已取消，连接已释放。", ""); }
            catch (Exception e) { report = new(false, "调试未完成，请检查配置或驱动。", e.GetBaseException().Message); }
            _dispatcher.TryPost(() =>
            {
                _stop = null;
                stop.Dispose();
                _log.Text = report.Log;
                LastReport = report.Html;
                Status(report.Summary, report.Passed);
                Refresh();
            });
        });
    }
}
