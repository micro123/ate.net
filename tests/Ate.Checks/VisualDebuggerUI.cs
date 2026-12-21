using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    internal static void DebuggerUI(string root, bool capture)
    {
        using var app = new PcsWorkspace(root);
        var ui = app.Ui;
        var desk = app.Desk;
        desk.AttachWindow(ui.Window);
        var path = Path.Combine(root,"NestedCalls.atevis");
        StationChecks.NestedCalls().Save(path);
        ui.WaitForIdle();
        TreeDataGrid<string> Table() => (TreeDataGrid<string>)app.View("Board").Content!;
        Grid Name(int index)
        {
            var tree = Table();
            tree.ScrollIntoView(index);
            ui.WaitForIdle();
            var row = (DataGridRow)((ContainerControl)tree.GetRealizedItem(index)!).Children[0];
            return (Grid)row.Children[0];
        }
        Button Mark(int index) => Name(index).Children.OfType<Button>().Single();
        Button Button(string id) => desk.Shell.Find<Button>(id);
        string Label(string id) => desk.Shell.Find<TextBlock>(id).Text;
        string Layout()
        {
            var workspace = desk.Shell.Find<DockLayout>("Workspace").Workspace;
            Check(workspace.TrySaveLayout(out var layout).Succeeded, "capture editor workspace");
            return layout!;
        }
        var original = Layout();
        var screen = desk.Shell.Find<Grid>("DebugScreen");
        Ate.Views.DebugInspector Info() => desk.DebugPanel!;
        Panel Form() => (Panel)Info().RuleView.Content!;
        Rect[] Viewports() => [Info().StackView.WindowBounds, Info().ValueView.WindowBounds, Info().PointsView.WindowBounds];
        Rect[]? initial = null;
        Grid[]? valueRows = null;
        void Pause(string step, bool editing = false)
        {
            var limit = System.Diagnostics.Stopwatch.StartNew();
            while ((!desk.Paused || desk.Selected != step) && limit.ElapsedMilliseconds < 5000) ui.Pump(10);
            ui.WaitForIdle();
            Check(desk.Paused && desk.Selected == step && screen.IsEffectivelyVisible &&
                !desk.Shell.Find<DockLayout>("Workspace").Visible &&
                app.View("Board").IsEffectivelyVisible && desk.Log.IsEffectivelyVisible,
                $"pause {step}, selected {desk.Selected}, {desk.Status}");
            if (initial != null)
            {
                Check(initial.SequenceEqual(Viewports()), "debug section moved during stepping " + step);
                Check(valueRows!.SequenceEqual(Info().Variables.Children.OfType<Grid>()), "value rows were replaced " + step);
            }
            Check(Info().RulePane.Visible == editing && Info().Summary.IsEffectivelyVisible != editing, "explicit condition form only");
        }
        void End()
        {
            Check(desk.Pending.Wait(10000), "debug execution did not finish");
            ui.WaitForIdle();
            Check(!desk.Busy && !screen.Visible && desk.Shell.Find<DockLayout>("Workspace").Visible &&
                original == Layout() && app.View("Board").IsEffectivelyVisible && desk.Log.IsEffectivelyVisible,
                "restore editor workspace, board and output " + desk.Status);
        }
        void Action(string text)
        {
            var key = Form().Children.OfType<Button>().Single(b => b.Text == text);
            Info().RuleView.BringIntoView(key);
            app.Click(key);
        }
        void KeyPress(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            ui.PressKey(key,modifiers);
            ui.WaitForIdle();
        }
        void CheckArrow(int index, bool expected)
        {
            var area = Mark(index).WindowBounds;
            var pixels = ui.Screenshot();
            int found = 0;
            for (int y=(int)area.Y; y<(int)area.Bottom; y++)
            for (int x=(int)area.Right; x<area.Right+16; x++)
            {
                int i = 4*(y*(int)ui.Window.PixelSize.Width+x);
                if (Math.Abs(pixels[i]-153)<6 && Math.Abs(pixels[i+1]-80)<6 && pixels[i+2]<6) found++;
            }
            Check(expected ? found > 55 : found == 0, $"line {index+1} arrow pixels {found}, expected {expected}");
        }
        void EditFromMenu(int index)
        {
            var box = Name(index).WindowBounds;
            ui.ClickAt(box.X + 145, box.Y + 14, PointerButton.Right);
            ui.WaitForIdle();
            Check(ui.Context.FloatingWindows.Windows.Any(w => w.IsOpen && w.Content is MenuView), "breakpoint context menu");
            KeyPress(Key.Home);
            KeyPress(Key.Down);
            KeyPress(Key.Down);
            KeyPress(Key.Enter);
        }
        var fixedSteps = StationChecks.FixedSettings();
        var source = Ate.Simulation.SimulationRuntime.FromBench(Ate.Simulation.BenchSettings.Default());
        var conditionPoint = new VisualBreakpoint(1,5);
        Check(source.Blocks.Where(b => b.Kind == BlockKind.Device && conditionPoint.Valid(source,b))
            .Select(b => b.Id).SequenceEqual(["set"]), "only the device voltage setter has a numeric argument");
        Check(conditionPoint.Valid(fixedSteps,PanelActions.Make("enter", PanelOperation.Enter)) &&
            !conditionPoint.Valid(fixedSteps,PanelActions.Make("click", PanelOperation.Click)),
            "panel numeric setting versus parameterless click");
        var fixedPath = Path.Combine(root,"FixedSettings.atevis");
        fixedSteps.Save(fixedPath);
        desk.OpenInitialProject(fixedPath);
        ui.WaitForIdle();
        Panel? Dialog() => ui.Context.FloatingWindows.Windows.Where(w => w.IsOpen)
            .Select(w => w.Content).OfType<ContentDialog>().SingleOrDefault()?.Content as Panel;
        void DialogAction(string text) => app.Click(Dialog()!.Children.OfType<Panel>().Single().Children
            .OfType<Button>().Single(b => b.Text == text));
        void Condition(Panel form, string expected, int op, string number)
        {
            var fields = form.Children.OfType<Grid>().Single();
            var combo = (ComboBox)fields.Children[0];
            var input = (TextBox)fields.Children[1];
            Check(combo.IsFocused && form.Children.OfType<TextBlock>().Any(t => t.Text.Contains(expected)),
                "show breakpoint subject " + expected);
            int delta = op - combo.SelectedIndex;
            app.Click(combo);
            for (int i = 0; i < Math.Abs(delta); i++) KeyPress(delta < 0 ? Key.Up : Key.Down);
            KeyPress(Key.Enter);
            Check(combo.SelectedIndex == op && input.IsEnabled, "choose comparison");
            app.Click(input);
            input.Select(0, input.Text.Length);
            ui.CommitText(number);
            ui.WaitForIdle();
        }
        Table().SelectKeys(["read","supply"]);
        EditFromMenu(0);
        Check(desk.Selected == "supply" && Table().SelectedKeys.Count == 2 && Dialog() != null,
            "right click opens the chosen step within a selection " + desk.Status);
        Condition(Dialog()!, "5.01 V", 1, "5.01");
        ViewShot(ui,"breakpoint-supply",capture);
        DialogAction("设置断点");
        Check(Dialog() == null && Mark(0).ToolTipText!.Contains("设定值 ≥ 5.01 V"), "fixed supply condition");
        app.Click(Mark(1));
        Check(desk.Selected == "delay", "marker selects its step for subsequent commands");
        ui.Window.RequestResize(800,480);
        ui.WaitForIdle();
        KeyPress(Key.F9,KeyModifiers.Ctrl);
        Condition(Dialog()!, "20 ms", 2, "20");
        ViewShot(ui,"breakpoint-wait-800",capture);
        KeyPress(Key.Enter);
        Check(Dialog() == null && Mark(1).ToolTipText!.Contains("设定值 ≤ 20 ms"), "apply fixed wait via Enter");
        KeyPress(Key.F9,KeyModifiers.Ctrl);
        Condition(Dialog()!, "20 ms", 1, "NaN");
        DialogAction("更新断点条件");
        Check(Dialog()!.Children.OfType<TextBlock>().Any(t => t.Text.Contains("有限")),
            "invalid threshold shows an error in the editor");
        KeyPress(Key.Escape);
        Check(Dialog() == null && Mark(1).ToolTipText!.Contains("设定值 ≤ 20 ms"), "Esc keeps saved condition");
        EditFromMenu(3);
        Check(Dialog()!.Children.OfType<TextBlock>().Any(t => t.Text.Contains("执行后")) &&
            !Dialog()!.Children.OfType<Grid>().Any(), "a read has no pre-execution reading");
        DialogAction("设置断点");
        Check(Mark(3).ToolTipText!.Contains("始终暂停"), "ordinary breakpoint on a read");
        KeyPress(Key.F9,KeyModifiers.Ctrl);
        DialogAction("移除断点");
        Check(Dialog() == null && Mark(3).ToolTipText!.Contains("设置断点"), "remove an ordinary point");
        ui.Window.RequestResize(1440,900);
        ui.WaitForIdle();
        app.Button("Run");
        Pause("supply");
        Check(Label("DebugState").EndsWith("条件断点") && Label("DebugInput") == "设定值 5.01 V", "fixed voltage hit");
        app.Click(Name(2).Children.OfType<TextBlock>().Single());
        app.Click(Info().EditPoint);
        Condition(Form(), "0.75 A", 3, "0.75");
        ViewShot(ui,"breakpoint-load",capture);
        Action("设置断点");
        Check(Mark(2).ToolTipText!.Contains("设定值 > 0.75 A"), "load rule saved while paused");
        app.Button("Pause");
        Pause("delay");
        Check(Label("DebugState").EndsWith("条件断点") && Label("DebugInput") == "设定值 20 ms", "fixed wait hit");
        app.Button("Pause");
        End();
        Check(desk.Project.Digest() == fixedSteps.Digest(), "breakpoint changes do not edit the program");
        desk.OpenInitialProject(path);
        ui.WaitForIdle();
        app.Click(Mark(2));
        Check(Mark(2).ToolTipText!.Contains("始终暂停"), "line click sets breakpoint");
        app.Click(Name(2).Children.OfType<TextBlock>().Single());
        KeyPress(Key.F9);
        Check(Mark(2).ToolTipText!.Contains("设置断点"), "F9 removes breakpoint");
        KeyPress(Key.F11);
        Pause("inner");
        initial = Viewports();
        valueRows = Info().Variables.Children.OfType<Grid>().ToArray();
        Check(!Button("StepOut").IsEnabled, "no caller at top level");
        CheckArrow(0,true);
        KeyPress(Key.F10);
        Pause("outer");
        KeyPress(Key.F11);
        Pause("again");
        app.Button("Step");
        Pause("read");
        Check(Label("DebugPath") == "复核流程 › 复核采样 › 采样", "actual caller " + Label("DebugPath"));
        var read = valueRows.Single(row => ((TextBlock)row.Children[1]).Text == "read");
        app.Click(read.Children[0]);
        app.Click(Info().WatchesOnly);
        Check(read.Visible && valueRows.Count(row => row.Visible) == 1, "watch only selected variable");
        app.Click(Name(2).Children.OfType<TextBlock>().Single());
        Check(desk.Selected == "check" && Label("DebugPath").EndsWith("采样"), "browse a different step");
        CheckArrow(1,true);
        CheckArrow(2,false);
        KeyPress(Key.F9,KeyModifiers.Ctrl);
        var rule = Form().Children.OfType<Grid>().Single();
        var comparison = (ComboBox)rule.Children[0];
        Check(comparison.IsFocused, "Ctrl+F9 focuses the condition");
        comparison.SelectedIndex = 1;
        ((TextBox)rule.Children[1]).Text = "7";
        Action("设置断点");
        Check(Mark(2).ToolTipText!.Contains("≥ 7"), "conditional marker");
        app.Button("DebugLocate");
        Check(desk.Selected == "read", "return to instruction");
        KeyPress(Key.F11,KeyModifiers.Shift);
        Pause("check");
        Check(Label("DebugState").EndsWith("条件断点") && Label("DebugInput") == "输入 7 V" &&
            Info().WatchesOnly.IsChecked && ((TextBlock)read.Children[2]).Text == "7 V",
            "conditional breakpoint interrupts step out, live watch");
        app.Click(Info().WatchesOnly);
        initial = null;
        foreach (var (w,h) in new[] { (1440,900), (800,480), (1900,1016) })
        {
            ui.Window.RequestResize(w,h);
            ViewShot(ui,"debug-"+w,capture);
            CheckArrow(2,true);
            Check(Button("DebugView").WindowBounds.Right <= w && Info().ValueView.ViewportHeight > 80 &&
                app.View("Board").WindowBounds.Right <= Info().ValueView.WindowBounds.X &&
                ((DataGridRow)Name(2).Parent!).Children[3].WindowBounds.Right <= Table().WindowBounds.Right,
                $"debug view at {w}x{h}");
        }
        initial = Viewports();
        app.Click(Info().EditPoint);
        var update = Form().Children.OfType<Grid>().Single();
        var threshold = (TextBox)update.Children[1];
        threshold.Text = "NaN";
        Action("更新断点条件");
        Check(Info().RulePane.Visible && Mark(2).ToolTipText!.Contains("≥ 7"), "invalid threshold keeps the old rule");
        threshold.Text = "8";
        app.Button("StepOut");
        Pause("record", editing:true);
        Check(threshold.Text == "8" && threshold.IsEffectivelyVisible, "step preserved condition draft for original node");
        Action("更新断点条件");
        Check(!Info().RulePane.Visible && Mark(2).ToolTipText!.Contains("≥ 8") && initial.SequenceEqual(Viewports()),
            "editing original condition preserves the overview");
        app.Button("StepOut");
        Pause("loop");
        app.Button("StepOver");
        Pause("end");
        app.Button("Step");
        End();
        initial = null;
        CheckArrow(2,false);
        Check(Mark(2).ToolTipText!.Contains("≥ 8"), "updated point retained");
        app.Click(Mark(2));
        app.Click(Mark(4));
        app.Button("Run");
        Pause("again");
        Check(Label("DebugState").EndsWith("命中断点"), "ordinary breakpoint");
        app.Button("Stop");
        End();
        Check(Mark(4).IsEnabled, "line markers enabled after stopping at a breakpoint");
        app.Click(Mark(4));
        Check(desk.Project.Digest() == StationChecks.NestedCalls().Digest(), "debugging did not edit the project");
        ui.Window.RequestResize(800,480);
        ui.WaitForIdle();
        var many = StationChecks.NestedCalls();
        var readings = Enumerable.Range(1,28).Select(n => new Block("v"+n, BlockKind.Constant, "读数 "+n, Value:n, Unit:"V"));
        desk.Edit(many with { Blocks = [..readings, ..many.Blocks] },"v1");
        ui.WaitForIdle();
        original = Layout();
        KeyPress(Key.F11);
        Pause("v1");
        var values = Info().ValueView;
        values.VerticalOffset = 230;
        ui.WaitForIdle();
        float top = values.VerticalOffset;
        initial = Viewports();
        valueRows = Info().Variables.Children.OfType<Grid>().ToArray();
        for (int i = 2; i <= 4; i++)
        {
            app.Button("Step");
            Pause("v"+i);
            Check(top > 0 && values.VerticalOffset == top && ReferenceEquals(values,Info().ValueView),
                "a step reset the variable scroll position");
        }
        initial = null;
        app.Button("Stop");
        End();

        desk.Edit(new VisualProject("Parallel",
        [
            new("init", BlockKind.Read, "电压", Unit:"V"),
            new("par", BlockKind.Parallel, "并行"),
            new("one", BlockKind.Constant, "输入一","par",Value:1,Unit:"V"),
            new("two", BlockKind.Constant, "输入二","par",Value:2,Unit:"V"),
            new("report", BlockKind.Report, "记录",Input:"init",Unit:"V")
        ]),"init");
        KeyPress(Key.F11);
        Pause("init");
        Check(Button("Step").IsEnabled && !Button("StepOver").IsEnabled && !Button("StepOut").IsEnabled,
            "parallel steps have no unique return order");
        app.Button("Step");
        Pause("par");
        app.Button("Stop");
        End();
        Console.WriteLine("Visual debugger: markers, independent selection, nested stepping, live conditions, watches and layout passed");
    }
}
