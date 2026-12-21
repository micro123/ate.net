using System.Security.Cryptography;
using Ate;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;
using Segment = Ate.Views.MusicGuiDemo.Segment;

internal static partial class VisualChecks
{
    private static TestPlanDefinition MusicPlan() => TestPlanJson.Open(File.ReadAllBytes(Path.Combine(
        AppContext.BaseDirectory, "Fixtures", "Gui", "MusicSearch", "music-search.testplan.json")));

    private sealed class PreviewPlayer(string root) : IMusicGuiPlayer
    {
        internal static readonly Segment[] Search = [new(0, "TextBox", "other.query", true)];
        internal static readonly Segment[] Submit = [new(0, "Grid", "pane", false), new(1, "Button", "submit", true)];
        public string Screenshot => Path.Combine(root, "capture.png");
        public byte[]? Received;
        public string? ScreenshotDigest;
        public TaskCompletionSource<(Segment[]?, List<Segment[]>)>? Pending;
        public Segment[]? Picked;
        public bool Fail;

        public Task<(Segment[]? Picked, List<Segment[]> Tree)> PickAsync(bool tree, Action ready)
        {
            if (Fail) throw new InvalidOperationException("模拟连接失败");
            if (tree) return Task.FromResult<(Segment[]?, List<Segment[]>)>((null, [Submit, Search]));
            ready();
            return Pending?.Task ?? Task.FromResult<(Segment[]?, List<Segment[]>)>((Picked, []));
        }

        public Task<string?> RunAsync(byte[] snapshot, Action<string> progress)
        {
            Received = snapshot;
            if (Fail) throw new InvalidOperationException("模拟执行失败");
            return Task.FromResult(ScreenshotDigest);
        }
    }

    internal static void PlanEditor(string root, string? playerPath = null, string? output = null)
    {
        Directory.CreateDirectory(root);
        var plan = MusicPlan();
        var file = Path.Combine(root, "copy.testplan.json");
        string? destination = file;
        var preview = new PreviewPlayer(root);
        IMusicGuiPlayer player = playerPath == null ? preview :
            new MusicGuiPlayer(Path.GetFullPath(playerPath), typeof(VisualChecks).Assembly.Location, root);
        MusicGuiDemo editor = null!;
        StudioToolWindow shell = null!;
        using (var ui = TestSession.Start("测试计划", () =>
        {
            editor = new(plan, player, Application.Current!.Dispatcher, () => destination);
            shell = TestPlanPreview.Create(plan, editor);
            return shell.Root;
        }, 800, 480, BackendKind.Offscreen, initialize: app => app.Theme = ConsoleBindings.StudioTheme()))
        {
            T Find<T>(string name) where T : Control =>
                WorkflowPage.Tree(shell.Root).OfType<T>().Single(c => c.Name == name);
            string Value(string name) => Find<TextBlock>(name).Text;
            void Click(string name)
            {
                ui.WaitForIdle();
                ui.Click(Locator.ByName(name));
                ui.WaitForIdle();
            }
            void Finish()
            {
                var until = Environment.TickCount64 + (playerPath == null ? 4000 : 80000);
                while (editor.Busy && Environment.TickCount64 < until) ui.Pump(10);
                ui.WaitForIdle();
                Check(!editor.Busy, editor.Status.Text);
            }
            void Capture(string name)
            {
                if (output == null || playerPath == null) return;
                using var stream = File.Create(Path.Combine(output, name + ".png"));
                PngImage.Write(stream, 800, 480, ui.Screenshot());
            }

            editor.AttachWindow(ui.Window);
            ui.WaitForIdle();
            var original = editor.Snapshot();
            var table = Find<TreeDataGrid<int>>("PlanSteps");
            var status = editor.Status.WindowBounds;
            Check(!Find<Button>("ViewGuiResult").IsEnabled && !Find<Button>("UndoGuiPick").IsEnabled, "initial commands");
            Click("PlanStep_focus");
            Check(Value("PlanStepTitle") == "聚焦搜索框", "select step by pointer");
            ui.PressKey(Key.Down);
            ui.WaitForIdle();
            Check(Value("PlanStepTitle") == "输入搜索词" && Value("PlanLocator") == "music.search.query", "follow keyboard selection");
            Click("Tree_search-text");
            Finish();
            Check(editor.Choices.Visible, editor.Status.Text);
            var list = Find<ComboBox>("GuiTargetList");
            var apply = Find<Button>("ApplyGuiTarget");
            var cancel = Find<Button>("CancelGuiTarget");
            Check(list.WindowBounds.Right < apply.WindowBounds.X && apply.WindowBounds.Right < cancel.WindowBounds.X &&
                cancel.WindowBounds.Right <= 800 && cancel.WindowBounds.Bottom < status.Y, "fit candidates into narrow inspector");

            if (playerPath != null)
            {
                int index = list.Items!.ToList().FindIndex(t => t.EndsWith("music.search.query", StringComparison.Ordinal));
                Check(index >= 0 && list.SelectedIndex == index, "preselect current music.net search control");
                Capture("plan-targets");
                Click("ApplyGuiTarget");
                Check(Value("PlanLocator").EndsWith("music.search.query", StringComparison.Ordinal) &&
                    !Find<Button>("UndoGuiPick").IsEnabled, "confirm existing locator without a redundant edit");
                Click("SaveGuiPlan");
                Check(File.ReadAllBytes(file).SequenceEqual(editor.Snapshot()), "live draft saved");
                Click("RunGuiDemo");
                Finish();
                Check(editor.Status.Text.StartsWith("测试通过") && Find<Button>("ViewGuiResult").IsEnabled &&
                    new FileInfo(player.Screenshot).Length > 1000, editor.Status.Text);
                Click("ViewGuiResult");
                Check(Find<Image>("GuiResultImage").Bitmap is { Width: > 100, Height: > 100 }, "live screenshot in Studio");
                Capture("plan-result");
                Click("BackToPlan");
                Console.WriteLine("music.net live control tree, Studio draft, original run ticket and result screenshot passed");
                return;
            }

            Click("ApplyGuiTarget");
            Check(editor.Status.Text.Contains("文本框") && editor.Choices.Visible && editor.Snapshot().SequenceEqual(original),
                "reject a button for text input without changing the selected step");
            ui.PressKey(Key.Escape);
            ui.WaitForIdle();
            Check(!editor.Choices.Visible && editor.Snapshot().SequenceEqual(original), "cancel candidate selection");
            Click("Tree_search-text");
            Finish();
            Click("PlanStep_search");
            Check(!editor.Choices.Visible && Value("PlanLocator") == "music.search.submit", "drop old list on selection");
            Click("Tree_search");
            Finish();
            Click("ApplyGuiTarget");
            Check(Value("PlanLocator") == "pane / submit" && Find<Button>("UndoGuiPick").IsEnabled &&
                editor.Dirty && Value("PlanIdentity").Contains("未保存"), "multi-segment path and draft marker");
            Click("PlanStep_search-text");
            preview.Picked = PreviewPlayer.Search;
            Click("Pick_search-text");
            Finish();
            Check(Value("PlanLocator") == "other.query" && editor.Status.WindowBounds == status, "updated selector");
            ui.PressKey(Key.S, KeyModifiers.Ctrl | KeyModifiers.Shift);
            ui.WaitForIdle();
            var saved = File.ReadAllBytes(file);
            var reopened = TestPlanJson.Open(saved);
            Check(!editor.Dirty && !Value("PlanIdentity").Contains("未保存") &&
                saved.SequenceEqual(editor.Snapshot()) && Equals(reopened.Main.Children[2].Arguments["locator"].Value,
                editor.Step(2).Arguments["locator"].Value) && TestPlanJson.Save(plan).SequenceEqual(original),
                "save and reopen immutable draft");
            using (var stream = File.Create(player.Screenshot)) PngImage.Write(stream, 800, 480, ui.Screenshot());
            Click("RunGuiDemo");
            Finish();
            Check(editor.Status.Text.Contains("无法核对") && !Find<Button>("ViewGuiResult").IsEnabled,
                "a leftover image with no receipt is not the current result");
            preview.ScreenshotDigest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(player.Screenshot)));
            ui.PressKey(Key.F5);
            Finish();
            Check(preview.Received!.SequenceEqual(saved) && Find<Button>("ViewGuiResult").IsEnabled, "run the current draft");
            Click("ViewGuiResult");
            var image = Find<Image>("GuiResultImage");
            Check(!table.IsEffectivelyVisible && image.Bitmap is { Width: 800, Height: 480 } &&
                image.WindowBounds.Y >= Find<Button>("BackToPlan").WindowBounds.Bottom &&
                image.WindowBounds.Bottom <= status.Y, "preview inside the workspace");
            var timestamp = File.GetLastWriteTimeUtc(player.Screenshot);
            using (var stream = File.Create(player.Screenshot)) PngImage.Write(stream, 800, 480, ui.Screenshot());
            File.SetLastWriteTimeUtc(player.Screenshot, timestamp);
            Click("OpenGuiResult");
            Check(editor.Status.Text.Contains("截图已变化"), "reject replaced screenshot with unchanged timestamp");
            File.Delete(player.Screenshot);
            Click("OpenGuiResult");
            Check(editor.Status.Text.Contains("截图已变化"), "missing screenshot keeps the loaded preview");
            ui.PressKey(Key.Escape);
            ui.WaitForIdle();
            Check(!editor.Preview.Visible && Value("PlanLocator") == "other.query", "Esc restores the selected step");
            Click("PlanStep_cancel");
            Check(!editor.TargetCommands.Visible && Value("PlanStepTitle") == "清理自动化输入", "cleanup cannot pick");
            ui.PressKey(Key.Z, KeyModifiers.Ctrl);
            ui.WaitForIdle();
            Check(Value("PlanLocator") == "music.search.query" && editor.Dirty && !Find<Button>("ViewGuiResult").IsEnabled,
                "undo after moving away changes the saved draft");
            Click("SaveGuiPlan");
            Check(editor.Status.Text.Contains("另存失败") && File.ReadAllBytes(file).SequenceEqual(saved), "cannot overwrite the previous plan");
            ui.Focus(Locator.ByName("PlanSteps"));
            ui.PressKey(Key.Left);
            ui.PressKey(Key.Left);
            ui.WaitForIdle();
            Check(table.ItemCount == 5 && !editor.TargetCommands.Visible, "collapse main phase");
            Click("UndoGuiPick");
            Check(table.ItemCount == 12 && Value("PlanLocator") == "music.search.submit" &&
                editor.Snapshot().SequenceEqual(original) && !Find<Button>("UndoGuiPick").IsEnabled, "undo reveals the affected step");

            preview.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Click("Pick_search");
            Check(editor.Busy && !Find<Button>("RunGuiDemo").IsEnabled && !Find<Button>("SaveGuiPlan").IsEnabled, "pick exclusion");
            Check(ui.Window.RequestCloseAsync().Result.Outcome == CloseOutcome.Cancelled && editor.ClosePrompt == null,
                "active pick keeps the window open without a save prompt");
            Click("PlanStep_search-text");
            Click("PlanStep_search");
            preview.Pending.SetResult((PreviewPlayer.Submit, []));
            Finish();
            Check(editor.Status.Text.Contains("切换") && editor.Snapshot().SequenceEqual(original), "ignore stale async pick");
            preview.Pending = null;
            preview.Picked = null;
            Click("Pick_search");
            Finish();
            Check(editor.Status.Text.Contains("取消") && editor.Snapshot().SequenceEqual(original), "picker cancelled");
            preview.Fail = true;
            Click("Pick_search");
            Finish();
            Check(editor.Status.Text.Contains("模拟连接失败") && editor.Snapshot().SequenceEqual(original), "picker offline");
            Click("RunGuiDemo");
            Finish();
            Check(editor.Status.Text.Contains("模拟执行失败") && !Find<Button>("ViewGuiResult").IsEnabled,
                "failed run has no link to old screenshot");

            int permits = 0;
            ui.Window.CloseRequested += _ => { permits++; return ValueTask.FromResult(CloseDecision.Cancel()); };
            void CloseDraft(string? action)
            {
                Check(ui.Window.RequestCloseAsync().Result.Outcome == CloseOutcome.Cancelled, "dirty close deferred");
                ui.WaitUntil(() => editor.ClosePrompt != null, "prompt for the unsaved draft");
                ui.WaitForIdle();
                if (action == null) ui.PressKey(Key.Escape);
                else
                {
                    var button = WorkflowPage.Tree(editor.ClosePrompt!.Content!).OfType<Button>().Single(b => b.Text == action);
                    var rect = button.WindowBounds;
                    Check(rect.Y > 0 && rect.Right <= 800 && rect.Bottom <= 480, "visible close decision");
                    ui.ClickAt(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                }
                ui.WaitUntil(() => editor.ClosePrompt == null, "dismiss draft confirmation");
            }
            CloseDraft(null);
            Check(editor.Dirty && permits == 0 && editor.Snapshot().SequenceEqual(original), "Esc preserves unsaved changes");
            CloseDraft("另存并退出");
            Check(editor.Dirty && permits == 0 && File.ReadAllBytes(file).SequenceEqual(saved), "save collision prevents close");
            destination = null;
            CloseDraft("另存并退出");
            Check(editor.Dirty && permits == 0, "cancelled file picker prevents close");
            CloseDraft("不保存退出");
            Check(editor.Dirty && permits == 1, "later veto preserves draft and consumes the discard permission");
            destination = Path.Combine(root, "before-exit.testplan.json");
            CloseDraft("另存并退出");
            Check(!editor.Dirty && permits == 2 && File.ReadAllBytes(destination).SequenceEqual(original),
                "save copy before the next close request");
        }
        PlanBoundaryChecks(plan);
        Check(MusicGuiPlayer.Failure(1, "attach: Completed/Pass\nsearch: Completed/Fail\n   at Example").Message ==
            "请检查步骤 search: Completed/Fail", "report the relevant failed step");
        Check(!MusicGuiPlayer.Failure(1, "Unhandled exception. System.Exception: 错误\n   at Example").Message.Contains("Exception"),
            "keep the status line free of stack traces");
        Console.WriteLine("Studio test plan selection, edit, undo, draft snapshot, stale pick, error and privacy checks passed");
    }

    private static void PlanBoundaryChecks(TestPlanDefinition source)
    {
        var secret = source.Main.Children[2] with
        {
            Id = "secret", TypeId = "gui.text.secret",
            Arguments = new Dictionary<string, TestBinding>
            {
                ["text"] = new(TestBindingSource.Literal, TestValue.String("hidden-literal"))
            }
        };
        var nested = new TestStepDefinition { Id = "group", Kind = TestNodeKind.Sequence, Children = [secret] };
        var more = Enumerable.Range(0, 60).Select(i => new TestStepDefinition { Id = "step-" + i, TypeId = "example" });
        var inputs = new Dictionary<string, TestValue>(source.Configuration) { ["query"] = TestValue.String("hidden-input") };
        for (int i = 0; i < 20; i++) inputs.Add($"parameter-{i}", TestValue.String(new string('字', 60)));
        var plan = source with
        {
            Inputs = source.Inputs.Select(input => input with { Sensitive = input.Name == "query" }).ToArray(),
            Configuration = inputs,
            Main = source.Main with { Children = [source.Main.Children[2], nested, .. more] }
        };
        StudioToolWindow shell = null!;
        using var ui = TestSession.Start("只读计划", () => (shell = TestPlanPreview.Create(plan)).Root,
            1280, 720, BackendKind.Offscreen, initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        ui.WaitForIdle();
        var body = shell.Find<Border>("ToolBody");
        Control Find(string name) => WorkflowPage.Tree(body).Single(c => c.Name == name);
        var steps = (TreeDataGrid<int>)Find("PlanSteps");
        var inspector = (ScrollViewer)Find("PlanInspector");
        var toolbar = Find("PlanToolbar").WindowBounds;
        var caption = shell.Find<TextBlock>("ToolCaption").WindowBounds;
        var status = Find("PlanStatus").WindowBounds;
        ui.Focus(Locator.ByName("PlanSteps"));
        ui.PressKey(Key.Down);
        ui.PressKey(Key.Right);
        ui.PressKey(Key.Right);
        ui.WaitForIdle();
        Check(((TextBlock)Find("PlanStepTitle")).Text == secret.Title &&
            !WorkflowPage.Tree(body).OfType<Button>().Any(), "browse nested read-only steps");
        var texts = WorkflowPage.Tree(body).OfType<TextBlock>().ToArray();
        Check(texts.Count(t => t.Text == "••••") >= 4 &&
            !texts.Any(t => t.Text.Contains("hidden-") || t.ToolTipText?.Contains("hidden-") == true),
            "sensitive inputs and secret steps must be masked in summary, tooltip and details");
        inspector.ScrollToBottom();
        ui.WaitForIdle();
        Check(inspector.VerticalOffset > 0 && inspector.HorizontalOffset == 0 && steps.VerticalOffset == 0, "independent inspector scroll");
        ui.PressKey(Key.End);
        ui.WaitForIdle();
        Check(steps.VerticalOffset > 0 && inspector.VerticalOffset == 0 && steps.SelectedIndex == steps.ItemCount - 1 &&
            ((TextBlock)Find("PlanStepTitle")).Text == "清理自动化输入" &&
            shell.Find<TextBlock>("ToolCaption").WindowBounds == caption && Find("PlanToolbar").WindowBounds == toolbar &&
            Find("PlanStatus").WindowBounds == status, "separate sequence scroll and fixed chrome");
    }
}
