using System.Diagnostics;
using System.Text.Json;
using SimpleSharp.TestEngine;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;

namespace Ate.Views;

internal sealed class MusicGuiDemo(TestPlanDefinition plan, string playerAssembly, string checksAssembly, string workingDirectory)
{
    private readonly List<Button> _buttons = [];
    private readonly Stack<(int Index, TestStepDefinition Step, Action<TestStepDefinition> Display)> _undo = [];
    private readonly Button _undoButton = new() { Text = "撤销拾取", IsEnabled = false, Padding = new Thickness(16, 7) };
    private readonly Button _save = new() { Text = "另存计划…", Padding = new Thickness(16, 7) };
    private readonly TextBlock _status = new() { Name = "GuiDemoStatus", Text = "选一行点「拾取元素」，在播放器中点击目标。按 Esc 取消。", Wrap = true };
    private readonly Border _choices = new() { Visible = false };
    private readonly TestStepDefinition[] _steps = plan.Main.Children.ToArray();
    private IUiDispatcher _dispatcher = null!;
    internal bool Busy { get; private set; }
    internal byte[] Snapshot() => TestPlanJson.Save(plan with { Main = plan.Main with { Children = _steps } });
    internal sealed record Segment(int Relation, string Type, string Selector, bool ByAutomationId);

    internal static TestStepDefinition WithLocator(TestStepDefinition step, Segment[] path)
    {
        if (path.Length is < 1 or > 32 || path[0].Relation == 2 ||
            path.Any(s => s.Relation is < 0 or > 2 || string.IsNullOrEmpty(s.Type) || string.IsNullOrEmpty(s.Selector)))
            throw new InvalidDataException("拾取路径无效。");
        if (step.TypeId == "gui.text.commit" && path[^1].Type != "TextBox" ||
            step.TypeId == "gui.text.secret" && path[^1].Type != "PasswordBox")
            throw new InvalidDataException("输入步骤需要匹配的文本框。");
        var locator = TestValue.List(path.Select(s => TestValue.Record(new Dictionary<string, TestValue>
        {
            ["relation"] = TestValue.String(s.Relation switch { 0 => "descendant", 1 => "child", _ => "floating" }),
            ["type"] = TestValue.String(s.Type),
            ["by"] = TestValue.String(s.ByAutomationId ? "automationId" : "name"),
            ["selector"] = TestValue.String(s.Selector)
        })));
        return step with { Arguments = new Dictionary<string, TestBinding>(step.Arguments)
            { ["locator"] = new(TestBindingSource.Literal, locator) } };
    }

    private void SetBusy(bool busy)
    {
        Busy = busy;
        foreach (var button in _buttons) button.IsEnabled = !busy;
        _choices.Visible = false;
        _undoButton.IsEnabled = !busy && _undo.Count != 0;
    }

    internal Control? StepControls(TestStepDefinition step, Action<TestStepDefinition> display)
    {
        int index = Array.FindIndex(_steps, candidate => ReferenceEquals(candidate, step));
        if (index < 0 || step.Arguments.GetValueOrDefault("locator")?.Source != TestBindingSource.Literal) return null;
        var pick = new Button { Name = "Pick_" + step.Id, Text = "拾取元素", Padding = new Thickness(9, 4) };
        var tree = new Button { Name = "Tree_" + step.Id, Text = "控件树", Padding = new Thickness(9, 4) };
        _buttons.AddRange([pick, tree]);
        pick.Click += (_, _) => StartPick(false);
        tree.Click += (_, _) => StartPick(true);
        return new Panel { Orientation = Orientation.Horizontal, Spacing = 6 }.Add(pick, tree);

        void Apply(Segment[] path)
        {
            try
            {
                var updated = WithLocator(_steps[index], path);
                _undo.Push((index, _steps[index], display));
                _steps[index] = updated;
                display(updated);
                _undoButton.IsEnabled = true;
                _choices.Visible = false;
                _status.Text = $"已更新「{step.Title ?? step.Id}」 → {path[^1].Selector}。运行使用当前草稿，另存计划可保留修改。";
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException) { _status.Text = e.Message; }
        }

        async void StartPick(bool useTree)
        {
            if (Busy) return;
            SetBusy(true);
            _status.Text = $"正在为「{step.Title ?? step.Id}」打开演示曲库…";
            try
            {
                var result = await PickAsync(useTree).ConfigureAwait(false);
                _dispatcher.TryPost(() =>
                {
                    SetBusy(false);
                    if (result.Picked != null) Apply(result.Picked);
                    else if (result.Tree.Count != 0)
                    {
                        var list = new ComboBox { Items = result.Tree.Select(p => p[^1].Type + " · " + p[^1].Selector).ToArray(),
                            Width = 420, SelectedIndex = 0 };
                        var apply = new Button { Text = "应用到当前步骤" };
                        apply.Click += (_, _) => { if (list.SelectedIndex >= 0) Apply(result.Tree[list.SelectedIndex]); };
                        _choices.Child = new Panel { Orientation = Orientation.Horizontal, Spacing = 8 }.Add(list, apply);
                        _choices.Visible = true;
                        _status.Text = $"从控件树中选择「{step.Title ?? step.Id}」的目标，仅列出可唯一定位的控件。";
                    }
                    else _status.Text = "已取消拾取，原步骤保留。";
                });
            }
            catch (Exception e)
            {
                _dispatcher.TryPost(() => { SetBusy(false); _status.Text = "拾取未完成，原步骤保留。 " + e.Message; });
            }
        }
    }

    private async Task<(Segment[]? Picked, List<Segment[]> Tree)> PickAsync(bool tree)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = workingDirectory,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.GetFullPath(checksAssembly));
        start.ArgumentList.Add(tree ? "--gui-music-tree" : "--gui-music-pick");
        start.ArgumentList.Add(Path.GetFullPath(playerAssembly));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动拾取程序。");
        var errors = process.StandardError.ReadToEndAsync();
        Segment[]? picked = null;
        List<Segment[]> choices = [];
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line == "READY") _dispatcher.TryPost(() => _status.Text = "在蓝框窗口中点击目标控件，Esc 取消。");
            else if (line.StartsWith("PICK ", StringComparison.Ordinal)) picked = JsonSerializer.Deserialize<Segment[]>(line[5..]);
            else if (line.StartsWith("TREE ", StringComparison.Ordinal)) choices.Add(JsonSerializer.Deserialize<Segment[]>(line[5..])!);
        }
        await process.WaitForExitAsync().ConfigureAwait(false);
        var reason = await errors.ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException(reason.Trim().Split('\n').Last());
        return (picked, choices);
    }

    internal Control CreateControls(IUiDispatcher dispatcher, Func<string?> choosePlan)
    {
        _dispatcher = dispatcher;
        string player = Path.GetFullPath(playerAssembly);
        string checks = Path.GetFullPath(checksAssembly);
        string screenshot = Path.Combine(workingDirectory, "build", "validation", "music-search-window.png");
        var run = new Button { Text = "运行 GUI 测试", Name = "RunGuiDemo", Padding = new Thickness(16, 7) };
        var view = new Button { Text = "打开结果截图", IsEnabled = false, Padding = new Thickness(16, 7) };
        var status = _status;
        _buttons.AddRange([run, _save]);
        _undoButton.Click += (_, _) =>
        {
            if (!_undo.TryPop(out var entry)) return;
            _steps[entry.Index] = entry.Step;
            entry.Display(entry.Step);
            SetBusy(false);
            status.Text = "已恢复上一次拾取前的定位器。";
        };
        _save.Click += (_, _) =>
        {
            try
            {
                if (choosePlan() is not { } file) return;
                var bytes = Snapshot();
                using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
                stream.Write(bytes);
                status.Text = "已另存为 " + Path.GetFileName(file);
            }
            catch (Exception e) { status.Text = "另存失败，请选择新文件名。 " + e.Message; }
        };
        view.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(screenshot) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { status.Text = "无法打开结果截图。"; }
        };
        run.Click += async (_, _) =>
        {
            SetBusy(true);
            view.IsEnabled = false;
            status.Text = "正在启动 music.net…";
            try
            {
                await Run(player, checks, Snapshot(), message => dispatcher.TryPost(() => status.Text = message)).ConfigureAwait(false);
                dispatcher.TryPost(() =>
                {
                    status.Text = "通过 · 已核验搜索结果、截图和运行票据。";
                    view.IsEnabled = File.Exists(screenshot);
                });
            }
            catch (Exception error)
            { dispatcher.TryPost(() => status.Text = "测试未完成 · " + error.Message); }
            finally { dispatcher.TryPost(() => SetBusy(false)); }
        };
        var buttons = new Panel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttons.Add(run, view, _undoButton, _save);
        var controls = new Panel { Spacing = 6, Margin = new Thickness(0, 10, 0, 0) };
        controls.Add(buttons, status, _choices);
        return controls;
    }

    private async Task Run(string player, string checks, byte[] snapshot, Action<string> progress)
    {
        if (!File.Exists(player) || !File.Exists(checks))
            throw new InvalidOperationException("找不到 music.net 自动化测试版或 ATE.NET 验收程序。");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        foreach (string argument in new[] { checks, "--gui-music", player, "--window", "--plan-stdin" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 ATE.NET 验收程序。");
        var errors = process.StandardError.ReadToEndAsync();
        var output = ObserveProgress(process.StandardOutput, progress);
        using (var input = process.StandardInput.BaseStream)
            await input.WriteAsync(snapshot).ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);
        await output.ConfigureAwait(false);
        var diagnostics = await errors.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var details = diagnostics.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(3).Select(line => line.Trim());
            throw new InvalidOperationException(diagnostics.Length == 0 ? $"验收程序退出码 {process.ExitCode}。" :
                string.Join(" · ", details));
        }
    }

    private static async Task ObserveProgress(StreamReader reader, Action<string> progress)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith("music.net demo is open", StringComparison.Ordinal))
                progress("music.net 已打开，正在执行搜索用例…");
            else if (line.StartsWith("Search passed.", StringComparison.Ordinal))
                progress("搜索通过 · 播放器窗口将保留 15 秒。");
        }
    }
}
