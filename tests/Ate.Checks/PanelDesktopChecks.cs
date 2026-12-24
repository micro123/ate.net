using System.Diagnostics;
using Ate;
using Ate.Components;
using Ate.GuiAutomation.Runtime;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using Editor = Ate.GuiAutomation.Studio.EntryPoint;

internal static partial class StationChecks
{
    // The component is verified separately in the installed Studio process. Here expose the
    // real child to the test gesture driver without looking for any existing window.
    private sealed class PanelTestHost(PanelInstallation install) : IPanelHost
    {
        internal int Previews, Sessions;
        internal Action<PanelProcess,CancellationToken>? WhenReady;
        internal PanelSession? Current;
        public IPanelSession PreparePanel(VisualProject project, StationPlan plan, StationInput[] stations)
        {
            Check(project.HasPanel && stations is [{ Id: "A" }] && plan.Ids is ["A"] && !plan.Independent, "Studio station");
            Sessions++;
            return Current = new PanelSession(install);
        }
        public async Task<PanelControl[]> PreviewAsync(PanelOperation operation, bool pick, Action ready, CancellationToken token)
        {
            Previews++;
            Process? child = null;
            try
            {
                return await Editor.Preview(install, operation, pick, panel =>
                {
                    child = Process.GetProcessById(panel.ProcessId);
                    ready();
                    WhenReady?.Invoke(panel, token);
                }, token);
            }
            finally
            {
                if (child != null)
                {
                    using (child) Check(child.HasExited, "preview child was still present when returning to Studio");
                }
            }
        }
    }

    internal static void PanelDesktop(string root, string[] args)
    {
        Directory.CreateDirectory(root);
        var fixture = args.Length < 2 || args[1].StartsWith("--") ? null : new PanelTestHost(PanelChecks.Fixture(args[1]));
        if (args is ["--panel-desktop", var installed, "--win32", "--open-example", var project])
        {
            Check(VisualProject.Read(project) is { HasPanel: true }, "installed demo project");
            var data = Path.Combine(root, "demo");
            for (int i = 0; i < 2; i++)
                DeploymentChecks.Window(Path.Combine(installed, "Ate.Studio.exe"), data, project);
            Check(!Directory.EnumerateFiles(data, "source.atevis", SearchOption.AllDirectories).Any(),
                "opening the demo should not execute a test");
        }
        var backend = args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen;
        var compact = args.Contains("--compact");
        VisualDesk desk = null!;
        using var ui = TestSession.Start("Studio · 联合仿真", () =>
        {
            desk = new(root, Application.Current!.Dispatcher) { PanelHost = (IPanelHost?)fixture ?? GuiAutomationHost.Current };
            return desk.Shell.Root;
        }, compact ? 1080 : 1360, compact ? 640 : 900, backend,
            initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        ScrollViewer Scroll(string name) => desk.Shell.Find<ScrollViewer>(name);
        Panel Contents(string name) => (Panel)Scroll(name).Content!;
        Button Button(string group, string button) => Contents(group).Children.OfType<Button>().Single(x => x.Text == button || x.Name == button);
        void Use(string group, string name)
        {
            ui.WaitForIdle();
            if (group == "Tabs") StudioNavigation.Reveal(ui, desk, name);
            var button = Button(group, name);
            Scroll(group).BringIntoView(button);
            Click(ui, button);
        }
        T Field<T>(string name) where T : Control =>
            Contents("Inspector").Children.OfType<T>().Single(x => x.Name == name);
        void PreviewCommand(string name)
        {
            ui.WaitForIdle();
            var button = Contents("Inspector").Children.OfType<Grid>().SelectMany(g => g.Children)
                .OfType<Button>().Single(x => x.Name == name);
            Scroll("Inspector").BringIntoView(button);
            Click(ui, button);
        }
        void Toolbar(string name)
        {
            var command = desk.Shell.Find<Button>(name);
            if (!compact || name is not ("Undo" or "Redo")) { Click(ui, command); return; }

            // Below 1110 px the title bar's Edit menu owns these two commands.
            var item = desk.Shell.Find<MenuItem>(name + "Menu");
            var edit = (MenuButton)item.Parent!;
            Check(!command.Visible && item.IsEffectivelyEnabled && edit.Text == "编辑", "compact " + name);
            Click(ui, edit);
            Check(ui.Context.FloatingWindows.Windows.Any(w => w.IsOpen && w.Content is MenuView), "open Edit menu");
            ui.PressKey(name == "Undo" ? Key.Home : Key.End);
            ui.PressKey(Key.Enter);
            ui.WaitForIdle();
            Check(!ui.Context.FloatingWindows.Windows.Any(w => w.IsOpen && w.Content is MenuView), "invoke " + name);
        }
        void Idle() => Until(ui, () => !desk.Busy, () => desk.Status);
        Block Selected() => desk.Project.Blocks.Single(b => b.Id == desk.Selected);
        void InspectorTop()
        {
            Scroll("Inspector").VerticalOffset = 0;
            Scroll("Tools").VerticalOffset = 0;
            ui.WaitForIdle();
        }

        Check(!Contents("Tools").Children.OfType<Button>().Any(b => b.Name?.StartsWith("PanelTool.") == true), "ordinary project");
        Use("Tabs", "产品模板");
        Use("Board", "直流模块 · 四设备负载扫描");
        var original = desk.Project.Digest();
        Check(desk.Project.Schema == 3 && Selected().Container, desk.Status);
        Use("Tools", "PanelTool.Launch");
        Check(!desk.Project.HasPanel && desk.Status.Contains("主序列"), "nested launch " + desk.Status);
        desk.Select("temperature");
        foreach (var operation in Enum.GetValues<PanelOperation>())
        {
            Use("Tools", "PanelTool." + operation);
            Check(desk.Project.Schema == 4 && Selected().Panel?.Operation == operation, "tool " + operation + " " + desk.Status);
        }
        VisualRun.Check(desk.Project);
        foreach (var _ in Enum.GetValues<PanelOperation>()) Toolbar("Undo");
        Check(desk.Project.Digest() == original && desk.Project.Schema == 3, "schema rollback");
        Use("Tabs", "产品模板");
        Use("Board", "联合仿真 · 直流监视器与万用表");
        Check(desk.Project.Name == "DcPanel" && desk.Project.HasPanel && desk.Station == "A" &&
            !desk.Shell.Find<Button>("Target").IsEnabled, desk.Status);
        var baseline = desk.Project.Digest();
        desk.Select("enter");
        var source = Contents("Inspector").Children.OfType<ComboBox>().Single(x => x.Name != "PanelSelector");
        var entry = Field<TextBox>("PanelVoltage");
        Check(source.SelectedIndex == 1 && !entry.IsEnabled && Selected().Input == "target", "typed input");
        source.SelectedIndex = 0;
        entry.Text = "31";
        Check(entry.IsEnabled && !Button("Inspector", "应用参数").IsEnabled, "rejected setpoint");
        entry.Text = "5.125";
        Use("Inspector", "应用参数");
        Check(Selected() is { Input: "", Value: 5.125 }, desk.Status);
        Toolbar("Undo");
        desk.Select("reading");
        Field<ComboBox>("PanelSelector").SelectedIndex = 1;
        Check(!Button("Inspector", "应用参数").IsEnabled, "assertion cannot reuse V limits for A");
        Use("Inspector", "放弃本次输入");
        Use("Tools", "PanelTool.Assert");
        Field<ComboBox>("PanelSelector").SelectedIndex = 1;
        Check(Contents("Inspector").Children.OfType<TextBlock>().Any(b => b.Text.Contains("手动限值未换算")),
            "warn about manual thresholds after unit change");
        Use("Inspector", "应用参数");
        Check(Selected() is { Unit:"A", Panel.Control:"current" }, desk.Status);
        Toolbar("Undo");
        Check(Selected() is { Unit:"V", Panel.Control:"voltage" }, "undo manual unit selection");
        Toolbar("Undo");
        Check(baseline == desk.Project.Digest(), "undo inserted assertion");
        desk.Select("snapshot");
        var timeout = Field<TextBox>("PanelTimeout");
        foreach (var invalid in new[] { "99", "1.0", "30001", "text" })
        {
            timeout.Text = invalid;
            Check(!Button("Inspector", "应用参数").IsEnabled, "accepted invalid timeout " + invalid);
        }
        timeout.Text = "4500";
        Field<ComboBox>("PanelSelector").SelectedIndex = 1;
        Use("Inspector", "应用参数");
        Check(Selected().Panel is { Control: "voltage", TimeoutMs:4500 } && Selected().Unit == "", desk.Status);
        Toolbar("Undo");
        Check(baseline == desk.Project.Digest(), "undo panel changes");
        desk.Select("locate");
        InspectorTop();
        Preview(ui, args, "panel-editor");
        Toolbar("Save");
        string file = Path.Combine(root, "visual", "DcPanel.atevis");
        Toolbar("New");
        desk.Choose = () => file;
        Toolbar("Open");
        Check(desk.Project.Digest() == baseline, "reopened panel workflow " + desk.Status);
        Toolbar("Publish");
        Idle();
        Check(desk.LastPackage != null && RunPackage.Open(desk.LastPackage).Digest == baseline, "published " + desk.Status);
        Check(fixture == null || fixture is { Previews:0, Sessions:0 }, "implicit preview or launch");
        Console.WriteLine("Studio offline editing, all panel tools, voltage source, timeout, unit guards, undo, schema, reopen and package passed.");
        desk.Select("locate");
        if (fixture == null)
        {
            PreviewCommand("PanelBrowse");
            Idle();
            Check(desk.Status.Contains("自动化组件") && desk.Project.Digest() == baseline, "missing editor " + desk.Status);
            Toolbar("Run");
            Idle();
            Check(desk.Status.Contains("自动化组件") && !Directory.EnumerateFiles(root, "source.atevis", SearchOption.AllDirectories).Any(),
                "unapproved launch " + desk.Status);
            return;
        }

        // The picked control wins even if it cancels a pending dropdown edit.
        var first = PanelActions.Controls(PanelOperation.Enter).Single();
        Field<ComboBox>("PanelSelector").SelectedIndex = 1;
        fixture.WhenReady = (panel, token) => PanelChecks.Gesture(panel, first, token);
        PreviewCommand("PanelPick");
        Idle();
        Check(Field<ComboBox>("PanelSelector").SelectedIndex == 0 && !desk.Shell.Find<Button>("Undo").IsEnabled,
            "stale draft retained after picking the original element " + desk.Status);
        Toolbar("Save");
        Check(VisualProject.Read(file).Digest() == baseline, "save committed a stale selector");
        fixture.WhenReady = null;
        PreviewCommand("PanelBrowse");
        Idle();
        var area = Field<Border>("PanelCandidates");
        Check(area.Child is Panel && desk.Project.Digest() == baseline, "browse must be read only " + desk.Status);
        var matches = ((Panel)area.Child!).Children.OfType<Button>().ToArray();
        Check(matches.Any(b => b.Name == "PanelCandidate.apply") && matches.All(b => b.Name != "PanelCandidate.ready"),
            "only visible controls are returned");
        InspectorTop();
        Preview(ui, args, "panel-choices");
        var candidate = matches.Single(b => b.Name == "PanelCandidate.apply");
        Scroll("Inspector").BringIntoView(candidate);
        Click(ui, candidate);
        Check(Selected().Panel is { Control:"apply", Type:"Button" }, desk.Status);
        Toolbar("Undo");
        Check(desk.Project.Digest() == baseline, "undo candidate selection");
        desk.Select("locate");
        PreviewCommand("PanelBrowse");
        Idle();
        var stale = (Panel)Field<Border>("PanelCandidates").Child!;
        var oldChoice = stale.Children.OfType<Button>().Single(b => b.Name == "PanelCandidate.apply");
        Toolbar("Save");
        Scroll("Inspector").BringIntoView(oldChoice);
        Click(ui, oldChoice);
        Check(desk.Status.Contains("重新查找") && desk.Project.Digest() == baseline &&
            !Field<Border>("PanelCandidates").Visible, "stale candidate guard " + desk.Status);
        var current = PanelActions.Controls(PanelOperation.Read).Single(c => c.Id == "current");
        fixture.WhenReady = (panel, token) => PanelChecks.Gesture(panel, current, token);
        Field<TextBox>("PanelTimeout").Text = "6000";
        PreviewCommand("PanelPick");
        Idle();
        Check(Selected().Panel is { Control:"current", Type:"TextBlock", TimeoutMs:6000 } && Selected().Unit == "",
            "apply pick with draft " + desk.Status);
        Toolbar("Undo");
        Check(desk.Project.Digest() == baseline, "one undo restores the associated draft and locator");
        Toolbar("Redo");
        Check(Selected().Panel!.Control == "current", "redo Pick");
        Toolbar("Undo");
        desk.Select("click");
        PreviewCommand("PanelPick");
        Idle();
        Check(desk.Status.Contains("不支持") && desk.Project.Digest() == baseline, "wrong control " + desk.Status);

        using var ready = new ManualResetEventSlim();
        fixture.WhenReady = (_, _) => ready.Set();
        Field<TextBox>("PanelTimeout").Text = "7000";
        PreviewCommand("PanelPick");
        Until(ui, () => ready.IsSet || !desk.Busy, () => desk.Status);
        Check(desk.Busy && !Scroll("Board").IsEnabled && !Scroll("Inspector").IsEnabled &&
            !desk.Shell.Find<Button>("Run").IsEnabled && desk.Shell.Find<Button>("Stop").IsEnabled, desk.Status);
        Toolbar("Stop");
        Idle();
        Check(desk.Status.Contains("取消") && desk.Project.Digest() == baseline && Field<TextBox>("PanelTimeout").Text == "7000",
            "cancel must preserve draft " + desk.Status);
        Use("Inspector", "放弃本次输入");

        ready.Reset();
        using var resume = new ManualResetEventSlim();
        fixture.WhenReady = (panel, token) =>
        {
            ready.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10), token)) throw new TimeoutException();
            PanelChecks.Gesture(panel, current, token);
        };
        desk.Select("locate");
        PreviewCommand("PanelPick");
        Until(ui, () => ready.IsSet || !desk.Busy, () => desk.Status);
        desk.Select("shown");
        resume.Set();
        Idle();
        Check(desk.Selected == "shown" && desk.Status.Contains("丢弃") && desk.Project.Digest() == baseline, "stale result " + desk.Status);
        Check(fixture.Previews == 7 && fixture.Sessions == 0, "unexpected preview count");

        Toolbar("Step");
        Until(ui, () => desk.Paused || !desk.Busy, () => desk.Status);
        Check(desk.Paused && desk.Selected == "launch" && fixture.Current?.ProcessId == 0, "pause before launch " + desk.Status);
        Toolbar("Step");
        Until(ui, () => desk.Paused || !desk.Busy, () => desk.Status);
        Check(desk.Paused && desk.Selected == "locate" && fixture.Current?.ProcessId > 0, "actual child after step " + desk.Status);
        Toolbar("Pause");
        Idle();
        Check(desk.Status.Contains("合格") && fixture.Sessions == 1 && fixture.Current?.ProcessId == 0, desk.Status);
        Use("Tabs", "报告");
        var reportShot = Contents("Board").Children.OfType<Image>().Single(i => i.Name == "PanelCapture");
        Scroll("Board").BringIntoView(reportShot);
        Preview(ui, args, "panel-report");
        var html = Path.Combine(root, "joint-report.html");
        desk.ChoosePreviewPath = () => html;
        Use("Inspector", "导出打印版 HTML");
        Check(File.ReadAllText(html).Contains("data:image/png;base64,"), "panel image in the exported HTML");
        Use("Tabs", "运行历史");
        Use("Tools", "查询");
        Until(ui, () => desk.Status.Contains("1 条记录"), () => desk.Status);
        Click(ui, Contents("Board").Children.OfType<Button>().Single());
        Until(ui, () => Contents("Inspector").Children.OfType<Image>().Any(i => i.Name == "PanelCapture"), () => desk.Status);
        var shot = Field<Image>("PanelCapture");
        Scroll("Inspector").BringIntoView(shot);
        Check(shot.Bitmap != null && !string.IsNullOrEmpty(shot.ToolTipText) &&
            reportShot.ToolTipText == shot.ToolTipText, "archive and report use the same attachment");
        Preview(ui, args, "panel-history");
        Check(fixture.Previews == 7 && fixture.Sessions == 1, "history cannot open another child");
        Use("Tabs", "测试序列");
        desk.Select("snapshot");
        Use("Tools", "PanelTool.Screenshot");
        Field<ComboBox>("PanelSelector").SelectedIndex = 2;
        Use("Inspector", "应用参数");
        Check(Selected().Panel is { Operation:PanelOperation.Screenshot, Control:"current" }, desk.Status);
        desk.Shell.Find<TextBox>("ProjectName").Text = "TwoCaptures";
        Toolbar("Save");
        Toolbar("Run");
        Idle();
        Check(desk.Status.Contains("合格") && fixture.Sessions == 2 && fixture.Current?.ProcessId == 0, desk.Status);
        Use("Tabs", "报告");
        var screenshots = Contents("Board").Children.OfType<Image>().Where(i => i.Name == "PanelCapture").ToArray();
        Check(screenshots.Length == 2 && screenshots[0].ToolTipText != screenshots[1].ToolTipText, "two distinct image attachments");
        Use("Tabs", "运行历史");
        Use("Tools", "查询");
        Until(ui, () => desk.Status.Contains("1 条记录"), () => desk.Status);
        Click(ui, Contents("Board").Children.OfType<Button>().Single());
        Until(ui, () => Contents("Inspector").Children.OfType<ComboBox>().Any(c => c.Name == "PanelCaptureList"), () => desk.Status);
        var choices = Field<ComboBox>("PanelCaptureList");
        Image Displayed() => Contents("Inspector").Children.OfType<Border>().Select(b => b.Child)
            .OfType<Image>().Single(i => i.Name == "PanelCapture");
        Check(Displayed().ToolTipText == screenshots[0].ToolTipText, "full display attachment");
        choices.SelectedIndex = 1;
        ui.WaitForIdle();
        Check(Displayed().ToolTipText == screenshots[1].ToolTipText && fixture.Sessions == 2, "current control attachment");
        Console.WriteLine("Studio Win32 controls, live choices, gesture, undo/redo, mismatch, cancellation, stale response, step and history passed.");
    }
}
