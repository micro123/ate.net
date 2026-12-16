using System.Globalization;
using Ate.Views;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    internal readonly VisualShell Shell;
    internal VisualProject Project { get; private set; } = new("Untitled", []);
    internal string Selected = "";
    internal string Page = "序列";
    internal string Station = "A";
    private readonly string _storage;
    private readonly IUiDispatcher _dispatcher;
    private readonly Stack<VisualProject> _undo = [], _redo = [];
    private string? _path, _saved;
    private CancellationTokenSource? _stop;
    internal Task Pending = Task.CompletedTask;
    internal Func<string?>? Choose;
    internal Action? Scripts;
    private TextBox Name => Shell.Find<TextBox>("ProjectName");
    internal string Status { get => Shell.Find<TextBlock>("Message").Text; set => Shell.Find<TextBlock>("Message").Text = value; }
    internal string Log { get => Shell.Find<TextBlock>("Log").Text; set => Shell.Find<TextBlock>("Log").Text = value; }
    internal bool Busy => _stop != null;
    private string Folder => Path.Combine(_storage, "visual");
    private bool Dirty => _saved != Project.Digest() || Project.Name != Name.Text;

    public VisualDesk(string storage, IUiDispatcher dispatcher)
    {
        _storage = storage;
        _dispatcher = dispatcher;
        Shell = new(this);
        void Bind(string key, Action action) => Shell.Find<Button>(key).Click += (_, _) => Guard(action);
        Bind("New", () => Replace(new("Untitled", []), null));
        Bind("Open", () => { if (Choose?.Invoke() is { } path) Replace(VisualProject.Read(path), path); });
        Bind("Example", () => Replace(VisualExamples.LoadSweep(), null));
        Bind("Scripts", () => Scripts?.Invoke());
        Bind("Save", Save);
        Bind("Publish", () =>
        {
            VisualRun.Check(Project);
            Save();
            var file = RunPackage.Publish(Path.Combine(Folder, "packages"), Project);
            Log = file;
            Status = "已发布    " + Path.GetFileName(file);
        });
        Bind("Undo", () => Restore(_undo, _redo));
        Bind("Redo", () => Restore(_redo, _undo));
        Replace(Project, null);
    }

    internal void Guard(Action action)
    {
        try { if (!Busy) action(); else Status = "请先停止仿真"; }
        catch (Exception error) { Status = error.Message; }
    }

    private void Replace(VisualProject project, string? path)
    {
        if (_saved != null && Dirty) Save();
        Project = project;
        Name.Text = project.Name;
        _path = path;
        _saved = Project.Digest();
        _undo.Clear(); _redo.Clear();
        Selected = Project.Blocks.FirstOrDefault()?.Id ?? "";
        Page = "序列";
        Log = "选择左侧节点加入流程，在右侧配置参数。示例可载入负载扫描。";
        Refresh();
    }

    private void Save()
    {
        var snapshot = Project with { Name = Name.Text.Trim() };
        snapshot.Validate();
        var path = _path == null || snapshot.Name != Project.Name ? Path.Combine(Folder, snapshot.Name + ".atevis") : _path;
        if (File.Exists(path) && (_path != path || VisualProject.Read(path).Digest() != _saved))
            throw new IOException("文件已存在或被外部修改，请更换工程名后保存。");
        snapshot.Save(path);
        Project = snapshot;
        Name.Text = snapshot.Name;
        _saved = Project.Digest(); _path = path;
        Status = "已保存    " + path;
    }
    internal bool CanClose()
    {
        if (Busy) { Stop(); Status = "正在停止，请稍后关闭"; return false; }
        try { if (Dirty) Save(); return true; }
        catch (Exception e) { Status = e.Message; return false; }
    }

    internal void Edit(VisualProject next, string? selected = null)
    {
        next.Validate();
        _undo.Push(Project); _redo.Clear();
        Project = next;
        Selected = selected ?? Selected;
        Refresh();
    }
    private void Restore(Stack<VisualProject> source, Stack<VisualProject> target)
    {
        if (!source.TryPop(out var snapshot)) return;
        target.Push(Project);
        Project = snapshot with { Name = Project.Name };
        Refresh();
    }

    internal static Button Key(string text, Action action, int width = 0)
    {
        var button = new Button { Text = text, Height = 34 };
        if (width > 0) button.Width = width;
        button.Click += (_, _) => action();
        return button;
    }
    internal static TextBox Field(Panel panel, string label, string value)
    {
        var box = new TextBox { Text = value, Height = 34 };
        panel.Add(new TextBlock { Text = label }, box);
        return box;
    }
    internal static ComboBox Options(Panel panel, string label, string[] choices, string value)
    {
        var select = new ComboBox { Items = choices, SelectedIndex = Math.Max(0, Array.IndexOf(choices, value)), Height = 34 };
        panel.Add(new TextBlock { Text = label }, select);
        return select;
    }
    internal static double Number(TextBox box) => double.Parse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture);
    internal static string N(double d) => d.ToString("G", CultureInfo.InvariantCulture);
    private static string[] Pages => ["序列"];
    internal static string Label(BlockKind kind) => kind switch
    {
        BlockKind.Group => "子流程", BlockKind.Sweep => "遍历数值", BlockKind.IfFail => "如果超限",
        BlockKind.IfPass => "如果合格", BlockKind.Break => "跳出循环", BlockKind.Supply => "设置电源",
        BlockKind.Load => "设置负载", BlockKind.Read => "测量电压", BlockKind.Check => "上下限判定",
        BlockKind.ErrorPercent => "偏差复核", BlockKind.Wait => "等待 (ms)", BlockKind.Note => "记录值",
        BlockKind.Retest => "重新测量", _ => kind.ToString()
    };
    internal void Refresh()
    {
        var tabs = new Panel { Orientation = Orientation.Horizontal, Spacing = 5 };
        foreach (string page in Pages)
            tabs.Add(Key(page == Page ? "● " + page : page, () => Guard(() => { Page = page; Refresh(); }), 102));
        Shell.Find<ScrollViewer>("Tabs").Content = tabs;
        var tools = new Panel { Spacing = 4, Padding = new(6) };
        var props = new Panel { Spacing = 6, Padding = new(8) };
        var board = Shell.Find<ScrollViewer>("Board");
        Shell.Find<ScrollViewer>("Tools").Content = tools;
        Shell.Find<ScrollViewer>("Inspector").Content = props;
        Shell.Find<Button>("Undo").IsEnabled = _undo.Count != 0;
        Shell.Find<Button>("Redo").IsEnabled = _redo.Count != 0;
        Status = $"仿真   /   {Page}    {Project.Blocks.Length} 节点    {(Dirty ? "已修改" : Project.Name)}    ·    切换工程及退出时自动保存";
        Transport();
        Flow(tools, board, props);
    }

    private void Flow(Panel tools, ScrollViewer board, Panel props)
    {
        foreach (var kind in Enum.GetValues<BlockKind>().Where(k => k <= BlockKind.Retest))
            tools.Add(Key("+   " + Label(kind), () => Guard(() => Add(kind))));
        var list = new Panel { Padding = new(14), Spacing = 4 };
        list.Add(new TextBlock { Text = "测试序列     /     按行执行", Height = 36 });
        foreach (var b in Project.Blocks)
            list.Add(Key($"{(b.Id == Selected ? "▸" : "")}  {b.Id}    {b.Title}     {b.Input}   {b.Unit}", () => Guard(() => Select(b.Id))));
        board.Content = list;
        if (Project.Blocks.FirstOrDefault(x => x.Id == Selected) is { } node) Properties(props, node);
    }
    internal void Select(string id) { Selected = id; Refresh(); }
    internal void Add(BlockKind kind)
    {
        var id = "n" + Enumerable.Range(1, 513).First(i => Project.Blocks.All(b => b.Id != "n" + i));
        var block = new Block(id, kind, Label(kind), Value: kind switch { BlockKind.Supply => 5.01, BlockKind.ErrorPercent => 5, _ => 0 },
            Low: kind == BlockKind.ErrorPercent ? -1 : 4.95, High: kind == BlockKind.ErrorPercent ? 1 : 5.05,
            Unit: kind switch { BlockKind.Load or BlockKind.Sweep => "A", BlockKind.ErrorPercent => "%", BlockKind.Wait => "ms", _ => "V" },
            Values: kind == BlockKind.Sweep ? "0,0.5,1" : "");
        Edit(Project with { Blocks = [..Project.Blocks, block] }, id);
    }

    private void Properties(Panel panel, Block b)
    {
        var title = Field(panel, Label(b.Kind) + "   /   " + b.Id, b.Title);
        var prior = Project.Blocks.TakeWhile(x => x.Id != b.Id).ToArray();
        var choices = new[] { "" }.Concat(prior.Select(x => x.Id)).ToArray();
        var input = Options(panel, "输入变量", ["固定值", ..prior.Select(x => x.Title + " · " + x.Id)],
            prior.FirstOrDefault(x => x.Id == b.Input) is { } source ? source.Title + " · " + source.Id : "固定值");
        var value = Field(panel, "参数 / 参考值", N(b.Value));
        var unit = Field(panel, "单位", b.Unit);
        var low = b.Judge ? Field(panel, "下限", N(b.Low)) : null;
        var high = b.Judge ? Field(panel, "上限", N(b.High)) : null;
        var points = b.Kind == BlockKind.Sweep ? Field(panel, "遍历值（逗号分隔）", b.Values) : null;
        panel.Add(Key("应用参数", () => Guard(() => ReplaceBlock(b with
        {
            Title = title.Text, Input = choices[input.SelectedIndex], Value = Number(value), Unit = unit.Text,
            Low = low == null ? b.Low : Number(low), High = high == null ? b.High : Number(high), Values = points?.Text ?? b.Values
        }))), Key("删除", () => Guard(() => Edit(Project with { Blocks = Project.Blocks.Where(n => n != b).ToArray() }, ""))));
    }
    internal void ReplaceBlock(Block b) => Edit(Project with { Blocks = Project.Blocks.Select(n => n.Id == b.Id ? b : n).ToArray() }, b.Id);

    private void Transport()
    {
        var panel = new Panel { Spacing = 4 };
        panel.Add(Key("工位   " + Station, () => Guard(() => { Station = "ABCD"[("ABCD".IndexOf(Station) + 1) % 4].ToString(); Transport(); })),
            Key("▶   仿真", () => Guard(Start)), Key("停止", Stop));
        Shell.Find<ScrollViewer>("Transport").Content = panel;
    }
    private void Stop() => _stop?.Cancel();
    internal void Start()
    {
        var source = Project;
        var token = (_stop = new()).Token;
        Status = "正在仿真…";
        Pending = Task.Run(async () =>
        {
            string text;
            try
            {
                var batch = await VisualRun.Execute(_storage, source, [new(Station, "SIM-" + Station)], token);
                var r = batch.Results.Single();
                text = string.Join("\n", Ate.Scripts.ScriptBench.Describe(r));
            }
            catch (Exception e) { text = e.Message; }
            _dispatcher.TryPost(() => { _stop?.Dispose(); _stop = null; Log = text; Status = text.Split('\n')[0]; });
        });
    }
}
