using SimpleSharp.Gui.Charts;
using Ate;
using Ate.Visual;
using Ate.Controls;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void WaitForPlan(VisualDesk desk, TestSession ui)
    {
        Check(desk.Pending.Wait(30000), "background plan timeout " + desk.Status);
        ui.WaitForIdle();
        Check(!desk.Busy && desk.Shell.Find<Button>("Check").IsEnabled &&
            desk.Shell.Find<MenuItem>("PublishMenu").IsEnabled && !desk.Shell.Find<Button>("Stop").IsEnabled,
            "plan commands restored " + desk.Status);
    }

    private static void CheckFavorites(string root)
    {
        for (int pass = 0; pass < 2; ++pass)
        {
            VisualDesk desk = null!;
            using var ui = TestSession.Start("Favorites", () =>
            {
                desk = new(root, Application.Current!.Dispatcher);
                return desk.Shell.Root;
            }, 1440, 900, backend: BackendKind.Offscreen, initialize: app => app.Theme = ConsoleBindings.StudioTheme());
            Button[] Groups() => ((Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!).Children
                .OfType<Button>().Where(b => b.Visible && b.Text == "子流程").ToArray();
            Check(Groups().Length == pass + 1, "initial favorite count");
            var box = Groups()[0].WindowBounds;
            ui.ClickAt(box.X + 24, box.Y + 12, PointerButton.Right);
            ui.PressKey(Key.Enter);
            ui.WaitForIdle();
            Check(Groups().Length == 2 - pass && desk.Project.Blocks.Length == 0, "toggle favorite " + desk.Status);
        }
    }

    private static string Workspace(string root, string[] args)
    {
        var desktop = new ScreenGeometry(default, new(0,0,1600,1000), default, 1);
        Check(DesktopLayout.LaunchSize(desktop) == (1576,936), "missing desktop work area");
        Check(DesktopLayout.LaunchSize(desktop with { WorkArea = new(0,0,1500,900), Scale = 1.25f }) ==
            (1176,656), "scaled working area takes priority");
        Check(DesktopLayout.LaunchSize(desktop with { Monitor = new(0,0,800,480) }) == (800,480),
            "minimum launch dimensions");
        Check(DesktopLayout.LaunchSize(desktop with { Monitor = new(0,0,1920,1080), Scale = 2 }) == (936,480),
            "scaled output size without a global work area");
        string recovery = Path.Combine(root, "visual", "recovery");
        string orphan = Path.Combine(recovery, "2147483647-draft.atevis");
        VisualExamples.LoadSweep().Save(orphan);
        VisualDesk desk = null!;
        using var ui = TestSession.Start("Visual Studio", () =>
        {
            desk = new(root, Application.Current!.Dispatcher);
            return desk.Shell.Root;
        }, 1440, 900, backend: BackendKind.Offscreen, initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        desk.AttachWindow(ui.Window);
        bool Cancelled() => ui.Window.RequestCloseAsync().GetAwaiter().GetResult().Outcome == CloseOutcome.Cancelled;
        void Click(Control c)
        {
            ui.WaitForIdle();
            var r = c.WindowBounds;
            ui.ClickAt(r.X + r.Width / 2, r.Y + r.Height / 2);
            ui.WaitForIdle();
        }
        void Key(string id) => Click(desk.Shell.Find<Button>(id));
        var recover = desk.Shell.Find<MenuItem>("RecoverMenu");
        Check(recover.IsEnabled && recover.Children.OfType<MenuItem>().Single().Text.Contains("LoadSweep"), "show recovery");
        desk.ChooseSavePath = _ => null;
        desk.Guard(() => desk.Recover(orphan));
        Check(File.Exists(orphan) && desk.Project.Blocks.Length == 0, "cancel recovery");
        string restored = Path.Combine(root, "Recovered.atevis");
        File.WriteAllText(restored, "keep");
        desk.ChooseSavePath = _ => restored;
        desk.Guard(() => desk.Recover(orphan));
        Check(File.ReadAllText(restored) == "keep" && File.Exists(orphan), "protect existing file on recovery");
        File.Delete(restored);
        desk.Guard(() => desk.Recover(orphan));
        Check(!recover.IsEnabled && !File.Exists(orphan) && VisualProject.Read(restored).Name == "Recovered" &&
            desk.Project.Blocks.Length == 8, "restore into copy " + desk.Status);
        Key("Example");
        Check(desk.Project.Name == "LoadSweep", desk.Status);
        Key("Save");
        string path = Path.Combine(root,"visual","LoadSweep.atevis");
        Check(File.Exists(path), desk.Status);
        Key("Publish");
        WaitForPlan(desk, ui);
        Check(File.Exists(desk.LastPackage), desk.Status);
        desk.Choose = () => path;
        Key("New");
        Check(desk.Project.Blocks.Length == 0, "blank");
        Key("Check");
        WaitForPlan(desk, ui);
        Check(desk.Status.Contains("至少添加一项判定") && desk.Log.Lines.Last().Level == "错误",
            "invalid project check " + desk.Status);
        Key("Open");
        Check(desk.Project.Blocks.Length == 8, desk.Status);
        TreeDataGrid<string> Table() => (TreeDataGrid<string>)desk.Shell.Find<ScrollViewer>("Board").Content!;
        DataGridRow Row(int i) => (DataGridRow)((ContainerControl)Table().GetRealizedItem(i)!).Children[0];
        var table = Table();
        Check(table.ItemCount == 8 && table.IsExpanded("fail"), "expanded tree");
        TextBlock Cell(DataGridRow row, int i) => i == 0 ?
            ((Grid)row.Children[0]).Children.OfType<TextBlock>().Single() : (TextBlock)row.Children[i];
        Check(Row(0).Children.Count == 4 && Enumerable.Range(0,4).All(i => Cell(Row(0),i).ToolTip == null),
            "sequence cells leave overflow hints to the text layout");
        var arrow = Row(1).WindowBounds;
        ui.ClickAt(arrow.X + 10, arrow.Y + 16);
        ui.ClickAt(arrow.X + 10, arrow.Y + 16);
        ui.WaitForIdle();
        Check(table.ItemCount == 2 && !table.IsExpanded("amps"), "collapse sweep");
        ui.ClickAt(arrow.X + 10, arrow.Y + 16);
        ui.ClickAt(arrow.X + 10, arrow.Y + 16);
        ui.WaitForIdle();
        Check(table.ItemCount == 8, "expand sweep");
        void SaveCopy() { ui.PressKey(SimpleSharp.Gui.Key.S, KeyModifiers.Ctrl | KeyModifiers.Shift); ui.WaitForIdle(); }
        string copy = Path.Combine(root, "other", "Copy.atevis");
        desk.ChooseSavePath = _ => null;
        SaveCopy();
        Check(desk.Project.Name == "LoadSweep", "cancel save as");
        desk.ChooseSavePath = _ => copy;
        SaveCopy();
        Check(VisualProject.Read(copy).Name == "Copy" && desk.Project.Name == "Copy" &&
            VisualProject.Read(path).Name == "LoadSweep", "copy with own identity");
        Check(desk.Shell.Find<MenuItem>("RecentMenu").Children.Count == 3, "recent files");
        desk.ChooseSavePath = _ => path;
        SaveCopy();
        Check(desk.Project.Name == "Copy" && desk.Status.Contains("已存在"), "prevent overwrite");
        Key("Open");
        Check(desk.Project.Name == "LoadSweep", "switch back");
        Panel Inspector() => (Panel)desk.Shell.Find<ScrollViewer>("Inspector").Content!;
        TextBox Input(int i) => Inspector().Children.OfType<TextBox>().ElementAt(i);
        void Type(TextBox input, string value)
        {
            Click(input);
            input.Select(0, input.Text.Length);
            ui.CommitText(value);
            ui.WaitForIdle();
        }
        Click(Row(0));
        ui.PressKey(SimpleSharp.Gui.Key.F2);
        ui.CommitText("台架电源");
        ui.PressKey(SimpleSharp.Gui.Key.Escape);
        ui.WaitForIdle();
        Check(desk.Project.Blocks[0].Title == "电源设定", "cancel inline rename");
        ui.PressKey(SimpleSharp.Gui.Key.F2);
        ui.CommitText("台架电源");
        ui.PressKey(SimpleSharp.Gui.Key.Enter);
        ui.WaitForIdle();
        Check(desk.Project.Blocks[0].Title == "台架电源" && Input(0).Text == "台架电源", "inline rename " + desk.Status);
        Key("Undo");
        Type(Input(1), "5.02");
        Check(desk.Shell.Find<TextBlock>("Header").Text.Contains("待应用"), "pending property");
        Click(Row(4));
        Check(VisualProject.Read(Directory.GetFiles(recovery, "*.atevis").Single()).Blocks[0].Value == 5.02, "checkpoint edit");
        Check(desk.Project.Blocks[0].Value == 5.02 && desk.Selected == "test", "auto apply on selection " + desk.Status);
        Key("Undo");
        Check(desk.Project.Blocks[0].Value == 5.01, "undo property");
        Check(Directory.GetFiles(recovery).Length == 0, "remove clean checkpoint");
        Click(Row(0));
        bool Invalid(string hint) => !Inspector().Children.OfType<Button>().Single(b => b.Text == "应用参数").IsEnabled &&
            Inspector().Children.OfType<TextBlock>().Any(t => t.Visible && t.Text.Contains(hint));
        Type(Input(1), "NaN");
        Check(Invalid("有限数值"), "reject non-finite");
        Type(Input(1), "invalid");
        Check(Invalid("数值格式"), "inline validation");
        Click(Row(4));
        Check(desk.Selected == "supply" && Table().SelectedKey == "supply" && Input(1).Text == "invalid" &&
            Cancelled(), "protect invalid draft " + desk.Status);
        Click(Inspector().Children.OfType<Button>().Single(b => b.Text == "放弃本次输入"));
        Check(Input(1).Text == "5.01", "discard draft");
        Type(Input(0), "电源输入");
        Key("Save");
        Check(VisualProject.Read(path).Blocks[0].Title == "电源输入", "save uncommitted property");
        Key("Undo");
        Key("Save");
        Click(Row(4));
        Check(desk.Selected == "test", "select voltage limits");
        Type(Input(2), "5.10");
        Check(Invalid("下限"), "reversed range");
        Type(Input(2), "4.95");
        Check(!Invalid("下限"), "clear range hint");
        Click(Row(1));
        Type(Input(2), "1，x");
        Check(Invalid("第 2 个"), "bad sweep point");
        Click(Inspector().Children.OfType<Button>().Single(b => b.Text == "放弃本次输入"));
        Click(Row(4));
        var variable = Inspector().Children.OfType<ComboBox>().First();
        Check(variable.Items!.Cast<string>().SequenceEqual(new[] { "未连接 / 固定值", "电源设定 · supply", "读取电压 · meter" }), "voltage sources");
        Type(Input(1), "A");
        Check(variable.SelectedIndex == 0 && variable.Items!.Cast<string>().Contains("负载扫描 · amps") &&
            !variable.Items!.Cast<string>().Contains("读取电压 · meter"), "live unit filter");
        Click(Inspector().Children.OfType<Button>().Single(b => b.Text == "放弃本次输入"));
        Click(Row(5));
        Check(Inspector().Children.OfType<ComboBox>().Single().Items!.Cast<string>().SequenceEqual(
            new[] { "未连接 / 固定值", "输出电压 · test" }), "condition requires verdict");
        Click(Row(4));
        Check(desk.Log.ItemCount == 0, "fresh output");
        for (int i = 0; i < 3; i++) Key("Target");
        Key("Run");
        Check(desk.Pending.Wait(TimeSpan.FromSeconds(15)), "simulation");
        ui.WaitForIdle();
        var lines = desk.Log.Lines;
        Check(lines[0].Level == "开始" && lines[^1].Level == "失败" && lines.All(x => x.Station == "D") &&
            lines.Any(x => x.Level == "超限" && x.Message.Contains("4.92")), desk.Status);
        Check(desk.Log.GetRealizedItem(lines.Count - 1) != null, "follow last");
        if (args.Contains("--capture"))
        {
            using var file = File.Create("build/validation/visual.png");
            PngImage.Write(file, 1440, 900, ui.Screenshot());
        }
        var tools = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
        var search = (TextBox)tools.Children.OfType<Grid>().First().Children.OfType<TextBox>().Single();
        var groupButton = tools.Children.OfType<Button>().Single(b => b.Text == "子流程");
        var category = tools.Children.OfType<Button>().Single(b => b.Text.EndsWith("流程控制"));
        Click(category);
        Check(!groupButton.Visible, "collapse tools");
        Type(search, "group");
        Check(groupButton.Visible && !tools.Children.OfType<Button>().Single(b => b.Text == "设置电源").Visible, "filter tools");
        ui.PressKey(SimpleSharp.Gui.Key.Escape);
        ui.WaitForIdle();
        Check(!groupButton.Visible, "restore collapse after search");
        Click(category);
        Click(groupButton);
        Check(desk.Project.Blocks.Length == 9 && desk.Project.Blocks[5].Parent == "amps" &&
            desk.Project.Blocks[5].Kind == BlockKind.Group, "insert after selected step");
        Key("Undo");
        Check(desk.Project.Blocks.Length == 8, "undo");
        Key("Redo");
        Check(desk.Project.Blocks.Length == 9, "redo");
        Key("Undo");
        Click(Row(1));
        ui.PressKey(SimpleSharp.Gui.Key.Delete);
        ui.WaitForIdle();
        Check(desk.Project.Blocks.Length == 1 && desk.Selected == "supply", "delete sweep subtree");
        Key("Undo");
        Click(Row(3));
        ui.PressKey(SimpleSharp.Gui.Key.Delete);
        ui.WaitForIdle();
        Check(desk.Project.Blocks.Length == 8 && desk.Status.Contains("输出电压"), "protect input");
        Click(Row(1));
        ui.PressKey(SimpleSharp.Gui.Key.Up, KeyModifiers.Ctrl);
        ui.WaitForIdle();
        Check(desk.Project.Blocks[0].Id == "amps" && desk.Project.Blocks[7].Id == "supply", "move subtree");
        ui.PressKey(SimpleSharp.Gui.Key.Z, KeyModifiers.Ctrl);
        ui.WaitForIdle();
        Check(desk.Project.Blocks[0].Id == "supply", "restore subtree");
        Click(Row(1));
        void Shortcut(SimpleSharp.Gui.Key key)
        {
            ui.PressKey(key, KeyModifiers.Ctrl);
            ui.WaitForIdle();
        }
        Shortcut(SimpleSharp.Gui.Key.D);
        Check(desk.Project.DisabledSteps().Count == 7 && Cell(Row(7),0).Text.Contains("停用"), "disable inherited");
        Reject(() => VisualRun.Check(desk.Project));
        Shortcut(SimpleSharp.Gui.Key.D);
        Check(desk.Project.DisabledSteps().Count == 0, "restore inherited");
        Shortcut(SimpleSharp.Gui.Key.C);
        Shortcut(SimpleSharp.Gui.Key.V);
        var copies = desk.Project.Blocks[8..];
        Check(copies.Length == 7 && copies[1].Input == copies[0].Id && copies[3].Input == copies[2].Id &&
            copies[6].Parent == copies[4].Id, "copy nested references " + desk.Status);
        VisualRun.Check(desk.Project);
        Key("Undo");
        Click(Row(3));
        Table().SelectKeys(["meter", "test", "fail", "verify"]);
        Shortcut(SimpleSharp.Gui.Key.C);
        Shortcut(SimpleSharp.Gui.Key.V);
        Check(desk.Project.Blocks.Length == 13, "multi-copy once per descendant " + desk.Status);
        Key("Undo");
        foreach (var (width,height) in new[] { (1024,600), (1280,720), (1920,1080) })
        {
            ui.Window.RequestResize(width,height);
            ui.WaitForIdle();
            foreach (string key in new[] { "New", "Open", "Save", "Target", "Run", "Pause", "Step", "Stop", "Check", "WorkflowMcp", "Publish", "Example", "Scripts" })
            {
                var command = desk.Shell.Find<Button>(key);
                CheckIcon(command);
                Check(command.WindowBounds.Right <= width, $"toolbar icon {key} {width}");
            }
            var rows = Table();
            var first = Row(0).Children;
            for (int j = 1; j < rows.RealizedCount; j++)
            {
                var row = Row(j);
                for (int i = 0; i < 4; i++)
                {
                    Check(Cell(row,i).Text.Length > 0, $"empty row {j} cell {i}");
                    var cell = row.Children[i].WindowBounds;
                    var column = first[i].WindowBounds;
                    Check((i == 0 ? cell.X >= column.X : Math.Abs(cell.X - column.X) < 1) &&
                        Math.Abs(cell.X + cell.Width - column.X - column.Width) < 1 &&
                        cell.Y >= row.WindowBounds.Y && cell.Bottom <= row.WindowBounds.Bottom,
                        $"cell bounds {width} {i}");
                }
            }
            var bar = desk.Shell.Find<Grid>("LogBar");
            float edge = bar.WindowBounds.X;
            foreach (var control in bar.Children)
            {
                var bounds = control.WindowBounds;
                Check(bounds.X >= edge - 1 && bounds.Right <= bar.WindowBounds.Right + 1 && bounds.Width > 0,
                    $"log filters {width} {bounds}");
                edge = bounds.Right;
            }
            var output = desk.Log.WindowBounds;
            var last = desk.Log.GetRealizedItem(desk.Log.ItemCount - 1)!.WindowBounds;
            Check(last.Bottom <= output.Bottom + 1 && last.Y >= output.Y, $"last output line {width} {last} {output}");
            var area = desk.Shell.Find<ScrollViewer>("Board").WindowBounds;
            Check(output.Y >= area.Y + area.Height && output.X >= area.X &&
                output.X + output.Width <= area.X + area.Width + 1, $"output bounds {width}");
            if (args.Contains("--capture"))
            {
                using var file = File.Create($"build/validation/visual-{width}.png");
                PngImage.Write(file, (int)ui.Window.PixelSize.Width, (int)ui.Window.PixelSize.Height, ui.Screenshot());
            }
        }
        ui.Window.RequestResize(1440, 900);
        ui.WaitForIdle();
        LogFilters(ui, desk, root, Click, args.Contains("--capture"));
        void Page(string page)
        {
            StudioNavigation.Reveal(ui, desk, page);
            var tabs = (Panel)desk.Shell.Find<ScrollViewer>("Tabs").Content!;
            var tab = tabs.Children.OfType<Button>().Single(b => b.Text.Trim().EndsWith(page));
            desk.Shell.Find<ScrollViewer>("Tabs").BringIntoView(tab);
            Click(tab);
            Check(desk.Page == page, "switch " + page);
        }
        NodeGraph Graph() => (NodeGraph)desk.Shell.Find<ScrollViewer>("Board").Content!;
        Point At(string id, float x, float y)
        {
            var graph = Graph();
            var camera = graph.CaptureViewState().RootCamera!.Value;
            var area = graph.WindowBounds;
            var p = graph.Data!.Find(id)!.Position;
            return new(area.X + area.Width / 2 + (p.X + x - camera.Center.X) * camera.Zoom,
                area.Y + area.Height / 2 + (p.Y + y - camera.Center.Y) * camera.Zoom);
        }
        void Drag(Point a, Point b)
        {
            ui.Drag(a.X, a.Y, b.X, b.Y, steps: 10);
            ui.WaitForIdle();
        }
        Drag(Center(Row(1)), Center(Row(0), .2f));
        Check(desk.Project.Blocks[0].Id == "amps" && desk.Project.Blocks[7].Id == "supply", "drag tree " + desk.Status);
        Key("Undo");
        var treeTools = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
        Drag(Center(treeTools.Children.OfType<Button>().Single(b => b.Text == "子流程")), Center(Row(5)));
        Check(desk.Project.Blocks[6] is { Parent: "fail", Kind: BlockKind.Group }, "drop into tree " + desk.Status);
        Key("Undo");
        Page("流程图");
        Check(Graph().Data!.Edges.Count == 7, "flow edges");
        void DropTool(bool data)
        {
            var palette = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
            var pt = Center(Graph(), .87f);
            Drag(Center(palette.Children.OfType<Button>().Single(b => b.Text == "子流程")), pt);
            var added = desk.Project.Blocks.Single(b => b.Id == desk.Selected);
            var actual = At(added.Id, 72, 14);
            Check(added.Kind == BlockKind.Group && (added.DataPosition != null) == data &&
                Math.Abs(actual.X - pt.X) < 7 && Math.Abs(actual.Y - pt.Y) < 7, $"drop graph {actual} vs {pt} {desk.Status}");
            Key("Undo");
            Check(desk.Project.Blocks.Length == 8, "undo graph drop");
        }
        var overview = ((Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!).Children.OfType<Border>().Single(b => b.Child is GraphOverview);
        var oldState = Graph().CaptureViewState();
        var beforeDigest = desk.Project.Digest();
        var target = Center(overview, .25f);
        ui.ClickAt(target.X, target.Y);
        ui.WaitForIdle();
        var state = Graph().CaptureViewState();
        Check(state.RootCamera!.Value.Center.Y < oldState.RootCamera!.Value.Center.Y &&
            state.RootCamera.Value.Zoom == oldState.RootCamera.Value.Zoom && state.SelectedNodeId == oldState.SelectedNodeId &&
            desk.Project.Digest() == beforeDigest, "minimap panning");
        Graph().Fit();
        ui.WaitForIdle();
        DropTool(false);
        var box = Tool("框选节点");
        desk.Shell.Find<ScrollViewer>("Tools").BringIntoView(box);
        Click(box);
        Drag(At("supply", -8, -8), At("amps", 100, 40));
        Check(Graph().SelectedNodeIds.ToHashSet().SetEquals(["supply", "amps"]), "box select " + desk.Status);
        Click(box);
        var titlePoint = At("supply", 68, 14);
        Drag(titlePoint, new(titlePoint.X, titlePoint.Y + 28));
        Check(desk.Project.Blocks[0].Y > 32 && desk.Project.Blocks[1].Y == desk.Project.Blocks[0].Y &&
            desk.Project.Blocks[2].Y == 0, "move selection " + desk.Status);
        Key("Undo");
        Check(desk.Project.Blocks.All(b => b.Y == 0), "undo selection move");
        var pos = At("meter", 70, 14);
        Drag(pos, new(pos.X - 40, pos.Y + 32));
        Check(desk.Project.Blocks[3].X != 0 && desk.Project.Blocks[3].Id == "meter", "move graph node");
        var flowPosition = desk.Project.Blocks[3];
        Check(flowPosition.X % 8 == 0 && flowPosition.Y % 8 == 0, "snap movement");
        Page("数据流");
        Check(Graph().Data!.Find("meter")!.Position.X != flowPosition.X, "separate graph position");
        DropTool(true);
        var dataPos = At("meter", 70, 14);
        Drag(dataPos, new(dataPos.X - 32, dataPos.Y - 48));
        var moved = desk.Project.Blocks[3];
        Check(moved.DataPosition != null && moved.X == flowPosition.X && moved.Y == flowPosition.Y, "data position independent");
        Key("Save");
        Check(VisualProject.Read(path).Blocks[3] == moved, "persist both graph positions");
        var toolScroll = desk.Shell.Find<ScrollViewer>("Tools");
        var arrange = ((Panel)toolScroll.Content!).Children.OfType<Button>().Single(b => b.Text == "自动布局");
        toolScroll.BringIntoView(arrange);
        Click(arrange);
        Check(desk.Project.Blocks.All(b => b.DataPosition != null) && desk.Project.Blocks[3].X == flowPosition.X, "auto arrange");
        Key("Undo");
        Check(desk.Project.Blocks[3] == moved, "undo automatic arrangement");
        Key("Undo");
        Check(desk.Project.Blocks[3] == flowPosition, "undo data position");
        Page("流程图");
        Key("Undo");
        Key("Save");
        Drag(At("test", 146, 38), At("meter", 0, 38));
        Check(desk.Project.Blocks[3].Id == "meter" && desk.Status.Contains("上游"), "reject forward reference " + desk.Status);
        Check(!desk.Shell.Find<TextBlock>("Header").Text.Contains("待应用"), "selection alone must not create a draft");
        Drag(At("meter", 146, 38), At("load", 0, 38));
        Check(desk.Project.Blocks[2].Id == "meter", "wire successor " + desk.Status);
        Key("Undo");
        Page("积木");
        Point Center(Control control, float y = .5f)
        {
            var r = control.WindowBounds;
            return new(r.X + r.Width / 2, r.Y + r.Height * y);
        }
        Control Brick(int i) => ((Panel)desk.Shell.Find<ScrollViewer>("Board").Content!).Children[i];
        var origin = Center(Brick(1));
        var invalid = Center(Brick(5));
        ui.Move(origin.X, origin.Y);
        ui.Down();
        ui.Move(invalid.X, invalid.Y);
        ui.WaitForIdle();
        Check(desk.Status.Contains("禁止放置") && desk.Project.Blocks[1].Id == "amps", "reject descendant preview " + desk.Status);
        var before = Center(Brick(0), .2f);
        ui.Move(before.X, before.Y);
        ui.WaitForIdle();
        Check(desk.Status.Contains("之前") && desk.Project.Blocks[1].Id == "amps", "preview before " + desk.Status);
        ui.Up();
        ui.WaitForIdle();
        Check(desk.Project.Blocks[0].Id == "amps" && desk.Project.Blocks[7].Id == "supply", "drag subtree " + desk.Status);
        Key("Undo");
        var palette = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
        Drag(Center(palette.Children.OfType<Button>().Single(b => b.Text == "子流程")), Center(Brick(1)));
        Check(desk.Project.Blocks[2] is { Parent: "amps", Kind: BlockKind.Group }, "toolbox drop " + desk.Status);
        Key("Undo");
        Click(Brick(4));
        var inline = ((Panel)Brick(4)).Children.OfType<Grid>().Single().Children.OfType<TextBox>().First();
        if (args.Contains("--capture"))
        {
            using var file = File.Create("build/validation/bricks.png");
            PngImage.Write(file, 1440, 900, ui.Screenshot());
        }
        Type(inline, "5.1");
        Check(Invalid("下限") && Input(2).Text == "5.1", "shared limit draft");
        Type(Input(2), "4.9");
        Check(inline.Text == "4.9", "inspector to block");
        Click(inline);
        ui.PressKey(SimpleSharp.Gui.Key.Enter);
        ui.WaitForIdle();
        Check(desk.Project.Blocks[4].Low == 4.9, "apply block field");
        Key("Undo");
        Check(desk.Project.Blocks[4].Low == 4.95, "undo block field");
        Page("测试序列");
        Check(Table().ItemCount == 8, "flow roundtrip");
        void WaitPause(string id)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!desk.Paused && timer.ElapsedMilliseconds < 5000) { ui.Pump(); Thread.Sleep(1); }
            Check(desk.Paused && desk.Selected == id, "pause " + id + " " + desk.Status);
        }
        ui.PressKey(SimpleSharp.Gui.Key.F10);
        WaitPause("supply");
        ui.WaitForIdle();
        CheckIcon(desk.Shell.Find<Button>("Pause"), "play");
        Check(desk.Shell.Find<Button>("Pause").Text == "继续", "pause command changes to resume");
        Key("Step");
        WaitPause("amps");
        Check(desk.Log.Lines[^2] is { Step.Id: "supply", Level: "执行" } completed && completed.Message.EndsWith(" ms"),
            "step duration");
        Key("Step");
        WaitPause("load");
        Check(desk.Status.Contains("负载扫描 › 负载设定") && desk.Log.Lines[^1].Step?.Id == "load", "scope path " + desk.Status);
        ui.PressKey(SimpleSharp.Gui.Key.F5, KeyModifiers.Shift);
        Check(desk.Pending.Wait(10000), "stop paused");
        ui.WaitForIdle();
        Check(!desk.Busy && desk.Log.Lines[^1].Level == "停止", "stop debug " + desk.Status);
        Page("流程图");
        var cameraBefore = Graph().CaptureViewState().RootCamera;
        Key("Step");
        WaitPause("supply");
        Check(Graph().SelectedNodeId == "supply", "highlight first node");
        Key("Step");
        WaitPause("amps");
        Check(Graph().SelectedNodeId == "amps" && Graph().CaptureViewState().RootCamera == cameraBefore,
            "highlight without reloading graph");
        Key("Stop");
        Check(desk.Pending.Wait(10000), "stop graph debug");
        ui.WaitForIdle();
        Page("测试序列");
        Click(Row(0));
        var props = (Panel)desk.Shell.Find<ScrollViewer>("Inspector").Content!;
        Click(props.Children.OfType<Button>().Single(b => b.Text.Contains("设置断点")));
        Key("Run");
        WaitPause("supply");
        ui.PressKey(SimpleSharp.Gui.Key.F5);
        Check(desk.Pending.Wait(10000), "continue");
        ui.WaitForIdle();
        Check(!desk.Busy && desk.Log.Lines[^1].Level == "失败", "resume debug");

        void InspectClick(string text)
        {
            var button = Inspector().Children.OfType<Button>().Single(b => b.Text.Contains(text));
            desk.Shell.Find<ScrollViewer>("Inspector").BringIntoView(button);
            Click(button);
        }
        Click(Row(0));
        InspectClick("移除断点");
        Click(Row(1));
        InspectClick("监视变量");
        Click(Row(2));
        var rule = Inspector().Children.OfType<Grid>().Single();
        desk.Shell.Find<ScrollViewer>("Inspector").BringIntoView(rule);
        Click(rule.Children[0]);
        ui.PressKey(SimpleSharp.Gui.Key.Down);
        ui.PressKey(SimpleSharp.Gui.Key.Enter);
        ui.WaitForIdle();
        Type((TextBox)rule.Children[1], "0.5");
        InspectClick("设置断点");
        Key("Run");
        WaitPause("load");
        Check(desk.Status.Contains("输入 0.5") && desk.DebugPanel!.Variables.Children.OfType<Grid>().Any(row =>
            ((CheckBox)row.Children[0]).IsChecked && ((TextBlock)row.Children[1]).Text == "amps" &&
            ((TextBlock)row.Children[2]).Text == "0.5 A"), "conditional pause and watch " + desk.Status);
        Key("Pause");
        Check(desk.Pending.Wait(10000), "finish conditional run");
        ui.WaitForIdle();
        InspectClick("移除断点");
        Click(Row(1));
        InspectClick("移除监视");
        Page("仪器");
        Button Tool(string label) => ((Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!).Children.OfType<Button>().Single(b => b.Text.EndsWith(label));
        Click(Tool("模拟电压表"));
        void Advance(ComboBox box, int count)
        {
            desk.Shell.Find<ScrollViewer>("Inspector").BringIntoView(box);
            Click(box);
            for (int i = 0; i < count; ++i) ui.PressKey(SimpleSharp.Gui.Key.Down);
            ui.PressKey(SimpleSharp.Gui.Key.Enter);
            ui.WaitForIdle();
        }
        var driver = Inspector().Children.OfType<ComboBox>().ToArray();
        Advance(driver[1], 1);
        Advance(driver[3], 2);
        var instrument = (Panel)desk.Shell.Find<ScrollViewer>("Board").Content!;
        Click(instrument.Children.OfType<Button>().Single(b => b.Text == "手动试读"));
        Check(desk.Log.Lines[^1].Message.Contains("TX MEAS:VOLT:DC? (@1)   RX CH1,5.01,V"), desk.Log.Lines[^1].Message);
        Type(instrument.Children.OfType<TextBox>().Last(), "CH2,5.01,V");
        Click(instrument.Children.OfType<Button>().Single(b => b.Text == "解析响应"));
        Check(desk.Status.Contains("通道"), "reject wrong response " + desk.Status);
        InspectClick("应用配置");
        Check(desk.Project.Devices.Single().Link?.Response == "通道,数值,单位", "persist command " + desk.Status);
        Page("台架");
        Drag(At("dut", 146, 58), At("device:电压表1", 0, 38));
        Check(desk.Project.Devices.Single().Port == "" && desk.Status.Contains("LOAD"), "reject wrong port " + desk.Status);
        Click(Tool("未接线"));
        Check(Graph().SelectedNodeId == "device:电压表1" && Inspector().Children.OfType<Border>().Select(b => b.Child).OfType<Panel>().Single().Children
            .OfType<Button>().Any(b => b.Text == "编辑仪器"), "reveal unconnected instrument");
        Click(Tool("适应窗口"));
        Drag(At("dut", 146, 78), At("device:电压表1", 0, 38));
        Check(desk.Project.Devices.Single().Port == "VOUT", "wire meter " + desk.Status);
        Page("数据流");
        Drag(At("load", 146, 38), At("test", 0, 38));
        Check(desk.Project.Blocks[4].Input == "meter" && desk.Status.Contains("禁止连线"), "invalid unit feedback " + desk.Status);
        Drag(At("supply", 146, 38), At("test", 0, 38));
        Check(desk.Project.Blocks[4].Input == "supply", "input wire " + desk.Status);
        Key("Undo");
        Check(desk.Project.Blocks[4].Input == "meter", "input undo");
        Page("规格库");
        InspectClick("添加规格");
        var specPath = Path.Combine(root, "limits.xlsx");
        desk.ChooseSpecFile = _ => specPath;
        Click(Tool("导出 Excel"));
        Check(SpecWorkbook.Import(specPath).SequenceEqual(desk.Project.Specs), "Excel export " + desk.Status);
        using (var workbook = new ClosedXML.Excel.XLWorkbook(specPath))
        {
            var sheet = workbook.Worksheet("规格");
            sheet.Cell("D2").FormulaA1 = "1+3";
            workbook.Save();
            Reject(() => SpecWorkbook.Import(specPath));
            sheet.Cell("D2").Value = 4.90;
            workbook.Save();
        }
        Click(Tool("导入并比较 Excel"));
        Check(desk.Project.Specs.Single().Low == 4.95, "preview cannot change specs");
        var comparison = (Panel)desk.Shell.Find<ScrollViewer>("Board").Content!;
        Click(comparison.Children.OfType<Button>().Single(b => b.Text.StartsWith("应用 1 项")));
        Check(desk.Project.Specs.Single().Low == 4.9, "apply workbook " + desk.Status);
        Key("Undo");
        Check(desk.Project.Specs.Single().Low == 4.95, "undo workbook");
        Click(Tool("批量编辑"));
        var batchSpecs = (Panel)desk.Shell.Find<ScrollViewer>("Board").Content!;
        Button BatchAction(string label) => ((Grid)batchSpecs.Children[0]).Children.OfType<Button>().Single(b => b.Text == label);
        Click(BatchAction("增加一行"));
        var cells = ((Grid)batchSpecs.Children[^1]).Children.OfType<TextBox>().ToArray();
        Type(cells[0], "纹波");
        Type(cells[2], "mV");
        Type(cells[3], "6");
        Type(cells[4], "5");
        Click(BatchAction("应用整表"));
        Check(desk.Project.Specs.Length == 1, "reject invalid batch");
        Type(cells[3], "0");
        Click(BatchAction("应用整表"));
        Check(desk.Project.Specs.Length == 2, "apply spec grid " + desk.Status);
        Click(Tool("型号矩阵"));
        var matrix = (Panel)desk.Shell.Find<ScrollViewer>("Board").Content!;
        Check(matrix.Children.OfType<Grid>().SelectMany(g => g.Children).OfType<TextBlock>()
            .Any(t => t.Text.Contains("继承  0 … 5 mV")), "show inherited specification");
        Key("Undo");
        Key("Undo");
        Page("操作台");
        Click(Tool("四宫格"));
        var slots = ((Panel)desk.Shell.Find<ScrollViewer>("Board").Content!).Children.OfType<Grid>().Single();
        Drag(Center(slots.Children[0]), Center(slots.Children[2]));
        Check(desk.Project.Operator.Order == "CBAD", desk.Status);
        Click(Tool("设计信息卡"));
        Grid Cards() => (Grid)desk.Shell.Find<ScrollViewer>("Board").Content!;
        Drag(Center(Tool("添加状态")), Center(Cards(), .22f));
        Check(desk.Project.Dashboard.Length == 1, "drag dashboard " + desk.Status);
        Advance(Inspector().Children.OfType<ComboBox>().First(), 3);
        Type(Input(0), "复核 D");
        Type(Input(1), "8");
        Check(Cards().Children.OfType<Button>().Single().Text.Contains("复核 D    超限"), "preview field");
        InspectClick("应用信息卡");
        Check(desk.Project.Dashboard.Single() is { Width: 8, Field: "状态 D" }, desk.Status);
        Drag(Center(Cards().Children.OfType<Button>().Single()), Center(Cards(), .73f));
        Check(desk.Project.Dashboard[0].Y >= 4, "move dashboard " + desk.Status);
        Click(Tool("放大"));
        Check(Cards().Width == 750, "scale dashboard");
        Click(Tool("返回工位布局"));
        Key("Publish");
        WaitForPlan(desk, ui);
        var op = RunPackage.Open(desk.LastPackage!).Operation;
        Check(op.Order == "CBAD" && op.Layout == "tiles", "frozen operator " + desk.Status);
        Check(RunPackage.Open(desk.LastPackage!).Visual!.Dashboard.Single().Field == "状态 D", "frozen card");
        string dashboardPackage = desk.LastPackage!;
        foreach (var model in ProductModels.All)
        {
            Key("New");
            Check(desk.Project.Blocks.Length == 0, "blank product");
            Page("产品模板");
            var templates = (Panel)desk.Shell.Find<ScrollViewer>("Board").Content!;
            var template = templates.Children.OfType<Button>().Single(b => b.Text.StartsWith(model.Name));
            desk.Shell.Find<ScrollViewer>("Board").BringIntoView(template);
            Click(template);
            Check(desk.Project.Model == model.Id, "template " + desk.Status);
            Key("Publish");
            WaitForPlan(desk, ui);
            Check(File.Exists(desk.LastPackage), "publish " + desk.Status);
        }
        AuthorProducts(ui, desk, root, Click, Page, Tool);
        Key("New");
        Page("数据流");
        var captureTool = Tool("采集正弦波");
        toolScroll.BringIntoView(captureTool);
        Click(captureTool);
        Type(Input(1), "2");
        var scope = Inspector().Children.OfType<WaveformView>().Single();
        Check(scope.Visible && scope.Data!.Series[0].Data.Count == 64 &&
            Inspector().Children.OfType<TextBlock>().Any(t => t.Text.Contains("峰峰值 4 V")), "live capture preview");
        if (args.Contains("--capture"))
        {
            using var file = File.Create("build/validation/wave.png");
            PngImage.Write(file, 1440, 900, ui.Screenshot());
        }
        var deviation = Tool("标准差");
        toolScroll.BringIntoView(deviation);
        Click(deviation);
        Advance(Inspector().Children.OfType<ComboBox>().Single(), 1);
        Check(Inspector().Children.OfType<TextBlock>().Any(t => t.Text.Contains("标准差 1.41421 V")), "analysis preview");
        for (int n = 0; n < 4; ++n) Key("Undo");
        Check(desk.Project.Blocks.Length == 0, "clear signal test edits");
        AuthorSweep(ui, desk, Click, Type, Page, Tool);
        Page("台架");
        Drag(At("dut", 146, 78), At("device:电压表1", 0, 38));
        ReopenSweep(ui, desk, root, Click);

        Page("运行历史");
        void ReadHistory(Control control)
        {
            Click(control);
            Check(desk.HistoryPending.Wait(10000), "history timeout");
            ui.WaitForIdle();
        }
        var navigation = desk.Shell.Find<ScrollViewer>("Tabs");
        Check(((Panel)navigation.Content!).Children[^1].WindowBounds.Bottom <= navigation.WindowBounds.Bottom + 1, "active history tab visible");
        ReadHistory(Tool("查询"));
        Panel HistoryRows() => (Panel)desk.Shell.Find<ScrollViewer>("Board").Content!;
        var entries = HistoryRows().Children.OfType<Button>().ToArray();
        Check(entries.Length == 1 && HistoryRows().Children.OfType<Grid>().Any(), "history " + desk.Status);
        ReadHistory(entries.Single());
        Check(Inspector().Children.OfType<TextBlock>().Any(t => t.Text.Contains("4.92")) &&
            Inspector().Children.OfType<TextBlock>().Any(t => t.Text.Contains("归档校验通过")), "history details " + desk.Status);
        if (args.Contains("--capture"))
        {
            using var file = File.Create("build/validation/history.png");
            PngImage.Write(file, 1440, 900, ui.Screenshot());
        }
        var historyTools = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
        InspectClick("设为比较基准");
        desk.RunnerStorage = Path.Combine(root, "runner-history");
        VisualRun.Execute(desk.RunnerStorage, desk.Project, [new("A", "ARCHIVE-A")], default).GetAwaiter().GetResult();
        Click(historyTools.Children.OfType<ComboBox>().First());
        ui.PressKey(SimpleSharp.Gui.Key.Down);
        ui.PressKey(SimpleSharp.Gui.Key.Enter);
        ui.WaitForIdle();
        ReadHistory(Tool("查询"));
        ReadHistory(HistoryRows().Children.OfType<Button>().Single());
        var diff = Inspector().Children.OfType<TextBlock>().Select(t => t.Text).ToList();
        Check(diff.Any(t => t.Contains("0.075 V")) && diff.Any(t => t.Contains("仅基准")) &&
            diff.Any(t => t.Contains("仅当前")), "history deltas " + string.Join("/", diff));
        ReadHistory(Tool("清除比较基准"));
        Check(!Tool("清除比较基准").Visible, "clear history reference");
        Type(historyTools.Children.OfType<TextBox>().Single(), "no-matching-run");
        ReadHistory(Tool("查询"));
        Check(!HistoryRows().Children.OfType<Button>().Any(), "empty history");
        Page("报告");
        Drag(Center(Tool("工位")), Center(Tool("开始 UTC")));
        Check(desk.Project.Template?.Fields[0].Key == "start", "move report header");
        Type(Input(1), "2");
        Type(Input(3), "复核 <D>");
        InspectClick("应用模板");
        Key("Run");
        Check(desk.Pending.Wait(15000), "report simulation");
        ui.WaitForIdle();
        Grid PageButtons() => (Grid)HistoryRows().Children[0];
        Click(PageButtons().Children.OfType<Button>().Single(b => b.Text == "下一页"));
        Check(PageButtons().Children.OfType<TextBlock>().Single().Text.Contains("第 2 / 2 页") &&
            HistoryRows().Children.OfType<TextBlock>().Any(t => t.Text == "复核 <D>"), "report preview page");
        var htmlPath = Path.Combine(root, "preview.html");
        desk.ChoosePreviewPath = () => htmlPath;
        InspectClick("导出打印版");
        string preview = File.ReadAllText(htmlPath);
        Check(preview.Split("复核 &lt;D&gt;").Length == 3 && preview.Contains("第 2 / 2 页") &&
            preview.Contains("<meter") && preview.Contains("4.92"), "print preview and exported HTML");
        Key("Undo");
        Key("Undo");
        Page("测试序列");
        string firstFile = Path.Combine(root, "000First.atevis");
        string secondFile = Path.Combine(root, "001Second.atevis");
        (VisualExamples.LoadSweep() with { Name = "First" }).Save(firstFile);
        (VisualExamples.LoadSweep() with { Name = "Second" }).Save(secondFile);
        desk.ChooseProjects = () => [firstFile, secondFile, firstFile];
        void Generate(string action, params string[] values)
        {
            InspectClick(action);
            var editor = Inspector().Children.OfType<Panel>().Single(item => item.Visible);
            foreach (var (field, text) in editor.Children.OfType<TextBox>().Zip(values))
            {
                desk.Shell.Find<ScrollViewer>("Inspector").BringIntoView(field);
                Type(field, text);
            }
            var apply = editor.Children.OfType<Button>().Single();
            desk.Shell.Find<ScrollViewer>("Inspector").BringIntoView(apply);
            Click(apply);
            InspectClick("应用参数");
        }
        Page("工程文件");
        Click(Tool("添加多个工程"));
        TreeView<int> Files() => (TreeView<int>)desk.Shell.Find<ScrollViewer>("Board").Content!;
        void OpenFile(int index)
        {
            var tree = Files();
            tree.ScrollIntoView(index);
            ui.WaitForIdle();
            Click(tree.GetRealizedItem(index)!);
            Click(Tool("打开所选"));
        }
        OpenFile(0);
        Check(desk.Project.Name == "First", "first document " + desk.Status);
        Click(Row(1));
        Generate("生成等间距", "0", "2", "5");
        Check(desk.Project.Blocks[1].Values == "0, 0.5, 1, 1.5, 2", "sweep generator " + desk.Status);
        Key("Undo");
        Click(Row(4));
        Generate("按公差", "5", "0.1");
        Check(desk.Project.Blocks[4] is { Low: 4.9, High: 5.1 }, "tolerance generator " + desk.Status);
        Key("Undo");
        Click(Row(0));
        Type(Input(1), "5.04");
        Page("流程图");
        Page("工程文件");
        Files().SetExpanded(1, false);
        ui.WaitForIdle();
        OpenFile(1);
        Check(desk.Project.Name == "Second" && VisualProject.Read(firstFile).Blocks[0].Value == 5.04,
            "switch documents saves draft " + desk.Status);
        ui.PressKey(SimpleSharp.Gui.Key.W, KeyModifiers.Ctrl);
        ui.WaitForIdle();
        Check(!ui.Window.IsClosed && desk.Project.Name == "Untitled" && File.Exists(secondFile) &&
            desk.Shell.Find<MenuItem>("RecentMenu").Children.OfType<MenuItem>().Any(m => m.Text.StartsWith("001Second.atevis")),
            "close keeps the original file and recent entry " + desk.Status);
        Page("工程文件");
        Check(!WorkflowPage.Tree(Files()).OfType<TextBlock>().Any(t => t.Text == "001Second.atevis"),
            "closed document left the project tree");
        OpenFile(0);
        Check(desk.Page == "流程图" && desk.Project.Name == "First", "remember document page");
        Key("Undo");
        Check(desk.Project.Blocks[0].Value == 5.01, "restore document undo history");
        Page("测试序列");
        ui.PressKey(SimpleSharp.Gui.Key.F6);
        WaitForPlan(desk, ui);
        Check(desk.Status.Contains("检查通过"), "check shortcut " + desk.Status);
        ui.PressKey(SimpleSharp.Gui.Key.F1);
        ui.WaitForIdle();
        Check(desk.Page == "使用引导", "guide shortcut");
        var accent = Application.Current!.Theme.Accent;
        ui.PressKey(SimpleSharp.Gui.Key.T, KeyModifiers.Ctrl | KeyModifiers.Alt);
        ui.WaitForIdle();
        Check(!Application.Current!.Theme.Accent.Equals(accent), "switch theme");
        ui.PressKey(SimpleSharp.Gui.Key.T, KeyModifiers.Ctrl | KeyModifiers.Alt);
        ui.WaitForIdle();
        Check(Application.Current!.Theme.Accent.Equals(accent), "restore theme");
        Click(HistoryRows().Children.OfType<Button>().Single(b => b.Text == "打开测试序列"));
        Check(desk.Page == "测试序列", "guide navigation");
        var workspace = desk.Shell.Find<DockLayout>("Workspace").Workspace;
        Check(workspace.Resize("content", .62f).Succeeded, "resize output");
        ui.WaitForIdle();
        float outputHeight = desk.Log.WindowBounds.Height;
        StudioNavigation.Reveal(ui, desk, "使用引导");
        navigation.ScrollToBottom();
        ui.WaitForIdle();
        float offset = navigation.VerticalOffset;
        desk.Refresh();
        ui.WaitForIdle();
        Check(offset > 30 && Math.Abs(navigation.VerticalOffset - offset) < 1, "manual tab scroll survives same-page refresh");

        int vetoes = 0;
        bool veto = true;
        ui.Window.CloseRequested += _ =>
        {
            if (veto) vetoes++;
            return ValueTask.FromResult(veto ? CloseDecision.Cancel() : CloseDecision.Allow());
        };
        var chrome = desk.Shell.Find<WindowTitleBar>("Chrome");
        Click(chrome.Children.OfType<Button>().Single(b => b.Name == "WindowClose"));
        Check(ui.Window.TitleBarStatus.LastAction == "Close" && !ui.Window.IsClosed && desk.Status.Contains("保存"),
            "confirm dirty close from title bar " + desk.Status);
        ui.WaitForIdle();
        Button[] PromptButtons() => WorkflowPage.Tree(desk.ClosePrompt!.Content!).OfType<Button>().ToArray();
        Check(PromptButtons().Select(b => b.Text).SequenceEqual(["不保存退出", "取消", "保存并退出"]), "close prompt actions");
        Click(PromptButtons().Single(b => b.Text == "取消"));
        ui.WaitUntil(() => desk.ClosePrompt == null, "close prompt cancel");
        Check(Cancelled(), "cancel keeps dirty project");
        ui.WaitForIdle();
        Click(PromptButtons().Single(b => b.Text == "不保存退出"));
        ui.WaitUntil(() => vetoes == 1, "another participant cancelled discard");
        string checkpoint = Directory.GetFiles(recovery, "*.atevis").Single();
        Check(!ui.Window.IsClosed && VisualProject.Read(checkpoint).Digest() == desk.Project.Digest(),
            "cancelled discard must preserve recovery");
        desk.Edit(desk.Project with { Nominal = desk.Project.Nominal + .01 });
        Check(Cancelled() && vetoes == 1, "discard approval must not survive a veto");
        ui.WaitForIdle();
        Click(PromptButtons().Single(b => b.Text == "保存并退出"));
        ui.WaitUntil(() => vetoes == 2, "save and retry close");
        Check(!File.Exists(checkpoint) && desk.ClosePrompt == null, "saved project no longer needs recovery");
        Check(workspace.ResetAsync().GetAwaiter().GetResult().Succeeded, "reset workspace");
        ui.WaitForIdle();
        Check(desk.Log.WindowBounds.Height < outputHeight - 20, "default output outputHeight");
        desk.RestoreWorkspace().GetAwaiter().GetResult();
        ui.WaitForIdle();
        Check(Math.Abs(desk.Log.WindowBounds.Height - outputHeight) < 2, "restore output outputHeight");
        File.WriteAllText(Path.Combine(root, "visual", "workspace.json"), "invalid");
        desk.RestoreWorkspace().GetAwaiter().GetResult();
        ui.WaitForIdle();
        Check(desk.Log.Lines[^1].Message.Contains("无法恢复停靠布局") &&
            Math.Abs(desk.Log.WindowBounds.Height - outputHeight) < 2, "invalid layout preserves active workspace");
        veto = false;
        desk.Edit(desk.Project with { Nominal = desk.Project.Nominal + .02 });
        Check(File.Exists(checkpoint) && Cancelled(), "dirty close after earlier save");
        ui.WaitForIdle();
        var discard = PromptButtons().Single(b => b.Text == "不保存退出").WindowBounds;
        ui.ClickAt(discard.X + discard.Width / 2, discard.Y + discard.Height / 2);
        ui.WaitUntil(() => ui.Window.IsClosed, "explicit discard closes the window");
        Check(!File.Exists(checkpoint), "successful discard removes the checkpoint");
        return dashboardPackage;
    }
}
