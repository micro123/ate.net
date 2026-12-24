using Ate;
using Ate.Controls;
using Ate.Scripts;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void ViewShot(TestSession ui,string name,bool capture)
    {
        ui.WaitForIdle();
        if (!capture) return;
        var folder=Directory.CreateDirectory("build/validation/studio-views");
        using var file=File.Create(Path.Combine(folder.FullName,name+".png"));
        PngImage.Write(file,(int)ui.Window.PixelSize.Width,(int)ui.Window.PixelSize.Height,ui.Screenshot());
    }

    internal static void StudioMenu(string root,string[] args)
    {
        using var app=new PcsWorkspace(root,backend:args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen);
        var ui=app.Ui;
        var desk=app.Desk;
        desk.AttachWindow(ui.Window);
        var bar=desk.Shell.Find<MenuBar>("Menus");
        var file=bar.Children.OfType<MenuButton>().Single(m=>m.Text=="文件");
        var trigger=file.Children.OfType<Button>().Single();
        ui.WaitForIdle();
        var bounds=file.WindowBounds;
        var slot=desk.Shell.Find<Border>("MenuStatus");
        var title=desk.Shell.Find<TextBlock>("HeaderProject");
        float titleLeft=title.WindowBounds.X;
        void Shot(string name) => ViewShot(ui,"menu-"+name,args.Contains("--capture"));
        void Hover() => ui.Move(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
        void Appearance(bool locked)
        {
            ui.WaitForIdle();
            Check(slot.Child!.IsEffectivelyVisible==locked && file.WindowBounds==bounds &&
                bar.WindowBounds.Right<=slot.WindowBounds.X && slot.WindowBounds.Right<=title.WindowBounds.X &&
                title.WindowBounds.X==titleLeft,"menu status and stable title position");
            // Check the rendered label, not just the theme. A nested trigger may override the menu foreground.
            var image=ui.Screenshot();
            int width=(int)ui.Window.PixelSize.Width;
            float scale=ui.Window.Scale;
            (int Ink, int Paper) Range(Rect r)
            {
                int ink=255, paper=0;
                for (int y=(int)((r.Y+4)*scale);y<(int)((r.Bottom-4)*scale);++y)
                for (int x=(int)((r.X+3)*scale);x<(int)((r.Right-3)*scale);++x)
                {
                    int i=4*(width*y+x);
                    int value=(image[i]+image[i+1]+image[i+2])/3;
                    ink=Math.Min(ink,value);
                    paper=Math.Max(paper,value);
                }
                return (ink,paper);
            }
            var label=Range(bounds);
            var mark=Range(slot.WindowBounds);
            Check(locked ? label.Ink is >=95 and <=135 && label.Paper is >=235 and <250 && mark.Ink<150 :
                label.Ink<75 && label.Paper>=250 && mark.Ink>=250,$"menu locked={locked} ink/paper {label} mark {mark}");
        }
        Shot("enabled");
        Appearance(false);
        Hover();
        Shot("hover");
        app.Click(file);
        Shot("open");
        Check(ui.Context.FloatingWindows.Windows.Any(w=>w.IsOpen && w.Content is MenuView),"enabled menu opens");
        ui.PressKey(Key.Escape);
        ui.WaitForIdle();
        var view = bar.Children.OfType<MenuButton>().Single(m => m.Text == "调试");
        var environment = desk.Shell.Find<MenuItem>("EnvironmentMenu");
        var items = view.Children.OfType<MenuItem>().ToList();
        int at = items.IndexOf(environment);
        Check(at == 0, "Environment entry under Debug");
        bool clicked = false;
        environment.Click += (_, _) => clicked = true;
        app.Click(view);
        var menu = (MenuView)ui.Context.FloatingWindows.Windows.Single(w => w.IsOpen && w.Content is MenuView).Content;
        var popup = (Panel)menu.Children.OfType<ScrollViewer>().Single().Content!;
        var entry = popup.Children[at];
        var r = entry.WindowBounds;
        ui.Move(r.Right - 18, r.Y + r.Height / 2);
        ViewShot(ui, "menu-environment", args.Contains("--capture-environment"));
        app.Click(entry);
        Check(clicked && desk.Page == "测试环境", "Environment must open in the main workspace");
        app.Page("操作台");
        app.Choose("Tools","工位与仪器");
        Hover();
        Shot("disabled");
        Appearance(true);
        Check(!trigger.IsEffectivelyEnabled && !ui.Context.TryFocus(trigger),"disabled menu cannot take focus");
        app.Click(file);
        Check(!ui.Context.FloatingWindows.Windows.Any(w=>w.IsOpen && w.Content is MenuView),"disabled menu cannot open");
        Application.Current!.Theme=ConsoleBindings.StudioTheme(teal:true);
        ui.Window.RequestResize(800,480);
        Shot("compact");
        Appearance(true);
        ui.Window.RequestResize(1440,900);
        ui.WaitForIdle();
        var settings=(StationEditor)desk.Shell.Find<Border>("StationSettings").Child!;
        app.Click(settings.CancelKey);
        ui.Move(800,600);
        Shot("restored");
        Appearance(false);
        Check(file.WindowBounds==bounds && trigger.IsEffectivelyEnabled && ui.Context.TryFocus(trigger),
            "restored menu keeps its position and focus");
        ui.PressKey(Key.Down);
        ui.WaitForIdle();
        Check(ui.Context.FloatingWindows.Windows.Any(w=>w.IsOpen && w.Content is MenuView),"keyboard menu after return");
        ui.PressKey(Key.Escape);
        ui.WaitForIdle();
        Check(trigger.IsFocused,"Escape restores menu focus");
        Shot("keyboard");
        void FileCommand(string id)
        {
            var command = desk.Shell.Find<MenuItem>(id);
            var index = file.Children.OfType<MenuItem>().ToList().IndexOf(command);
            Check(index >= 0 && command.IsEnabled, id);
            app.Click(file);
            var open = (MenuView)ui.Context.FloatingWindows.Windows.Single(w => w.IsOpen && w.Content is MenuView).Content;
            var content = (Panel)open.Children.OfType<ScrollViewer>().Single().Content!;
            app.Click(content.Children[index]);
        }
        FileCommand("SignalExampleMenu");
        Check(desk.Project.Name == "FY3900_Scope", "open editable signal example from File");
        FileCommand("CloseProjectMenu");
        ui.WaitUntil(() => desk.ClosePrompt != null, "close project from File");
        Shot("close-project");
        app.Click(WorkflowPage.Tree(desk.ClosePrompt!.Content!).OfType<Button>().Single(b => b.Text == "不保存关闭"));
        ui.WaitUntil(() => desk.ClosePrompt == null, "discard from File");
        Check(!ui.Window.IsClosed && desk.Project.Name == "Untitled" && !desk.Shell.Find<MenuItem>("CloseProjectMenu").IsEnabled,
            "File command closes only the current project and disables repeated close at the start page");
        Console.WriteLine("Studio menu activation, disabled input, restored keyboard focus and File > Close Project passed");
    }

    private static void DeviceDirectoryView(string root, bool capture)
    {
        using var app = new PcsWorkspace(root);
        app.Page("设备角色");
        var ui = app.Ui;
        DeviceDirectory Directory() => (DeviceDirectory)app.View("Board").Content!;
        Button[] Matches() => Directory().Items.Children.OfType<Button>().Where(b => b.Visible).ToArray();
        var view = Directory();
        int count = Matches().Length;
        Check(count >= 12, "device catalogue contains simulation interfaces");
        foreach (var (width,height) in new[] { (1900,1016), (800,480), (1440,900) })
        {
            ui.Window.RequestResize(width,height);
            ViewShot(ui,"devices-" + width,capture);
            var first = (Grid)Matches()[0].Child!;
            Check(view.Query.Bounds.Width > 40 && view.Scroller.ViewportHeight > 60 &&
                view.Reset.WindowBounds.Right <= view.WindowBounds.Right + 1 &&
                first.Children[^1].WindowBounds.Right <= view.Scroller.WindowBounds.Right + 1 &&
                first.Children[1].WindowBounds.Right <= first.Children[^1].WindowBounds.X,
                "usable device catalogue at " + width + " " + view.Query.Bounds + " " + view.Scroller.WindowBounds);
        }
        view.Scroller.ScrollToBottom();
        ui.WaitForIdle();
        Check(view.Scroller.VerticalOffset > 0 && view.Query.WindowBounds.Bottom <= view.Scroller.WindowBounds.Y,
            "device search stays above the scroll area");
        view.Query.Text = "THERMOMETER";
        ui.WaitForIdle();
        Check(view.Scroller.VerticalOffset == 0 && Matches().Single().Text.Contains("温度采集"),"filter by interface");
        view.Transport.SelectedIndex = 1;
        ui.WaitForIdle();
        Check(Matches().Length == 0 && view.Items.Children.OfType<TextBlock>().Single().Visible,"no matching transport");
        app.Click(view.Reset);
        Check(Matches().Length == count && view.Query.Text == "", "reset catalogue filters");
        view.Query.Text = "读取温度";
        ui.WaitForIdle();
        app.Click(Matches().Single());
        Check(app.Panel("Inspector").Children.OfType<TextBox>().Single(t => t.Name == "RoleId").Text == "probe" &&
            app.Desk.Project.DeviceRoles == null, "configure before adding");
        app.Choose("Inspector","添加角色");
        Check(app.Desk.Project.DeviceRoles?.Single().Id == "probe",app.Desk.Status);
        app.Choose("Board","返回设备目录");
        Check(Matches().Length == count && app.Desk.Project.DeviceRoles?.Length == 1,"return to device directory");
        Console.WriteLine("Device catalogue filtering, sizing and role configuration passed");
    }

    private static void ScriptTextView(string root, bool capture)
    {
        using var app = new StudioFixture(Path.Combine(root,"script-view"), "build/validation", [], false, 1440, 900);
        var ui = app.Session;
        void Text(int file, string token, string name)
        {
            app.Model.OpenDocument(file);
            ui.WaitForIdle();
            var editor = app.Shell.Find<ScriptEditor>("Source" + file);
            int start = editor.Text.IndexOf(token, name == "js" ? editor.Text.IndexOf("let ", StringComparison.Ordinal) : 0, StringComparison.Ordinal);
            Check(start >= 0, "missing editor sample " + name);
            editor.GoTo(0);
            float indent = editor.CaretRect().X;
            editor.GoTo(start);
            var position = editor.CaretRect();
            editor.GoTo(start + token.Length);
            float end = editor.CaretRect().X;
            editor.GoTo(0);
            ui.WaitForIdle();
            var r = editor.WindowBounds;
            int width = (int)ui.Window.PixelSize.Width;
            float scale = ui.Window.Scale;
            int Ink()
            {
                var image = ui.Screenshot();
                int count = 0;
                for (int y = (int)((r.Y + position.Y + 1) * scale); y < (r.Y + position.Bottom - 1) * scale; y++)
                for (int x = (int)((r.X + position.X + 2) * scale); x < (r.X + end - 1) * scale; x++)
                {
                    int i = 4 * (y * width + x);
                    if (image[i] < 145 && image[i+1] < 145 && image[i+2] < 145) count++;
                }
                return count;
            }
            int plain = Ink();
            ViewShot(ui, "editor-" + name, capture);
            editor.GoTo(start,token.Length);
            ui.WaitForIdle();
            int selected = Ink();
            editor.GoTo(0);
            ui.WaitForIdle();
            Check(plain > 2 && selected > 2 && Ink() > 2 && indent is > 40 and < 90,
                $"{name} ordinary text: pixels {plain}, selected {selected}, first column {indent}");
        }
        Text(0, "load", "js");
        Text(3, ":", "json");
        app.Fill("Project","Sharp");
        app.Click("NewManagedKey");
        Text(2, "System", "cs");
        Console.WriteLine("C#, JavaScript and JSON unstyled text and gutter geometry passed");
    }

    internal static void StudioViews(string root,bool capture)
    {
        ScriptTextView(root, capture);
        StudioScrolling(root);
        DeviceDirectoryView(root, capture);
        using (var app=new PcsWorkspace(root))
        {
            var desk=app.Desk;
            var ui=app.Ui;
            desk.AttachWindow(ui.Window);
            app.Button("Example");
            foreach (var (page,shot) in new[]{("使用引导","guide"),("设备扩展","extensions"),("操作台","stations")})
            {
                desk.Page=page;
                desk.Refresh();
                ui.WaitForIdle();
                if (page=="操作台") app.Choose("Tools","工位与仪器");
                ViewShot(ui,shot,capture);
                if (page=="使用引导")
                {
                    Check(WorkflowPage.Tree(app.View("Board")).OfType<StudioUi.SequenceMarker>().Count()==7,
                        "seven guide destinations");
                    app.Choose("Board","打开测试序列");
                    Check(desk.Page=="测试序列","follow guide destination");
                    ui.PressKey(Key.F1);
                    ui.WaitForIdle();
                    Check(desk.Page=="使用引导","return to guide with F1");
                    ui.Window.RequestResize(800,480);
                    ViewShot(ui,"guide-compact",capture);
                    ui.Window.RequestResize(1440,900);
                }
                if (page=="设备扩展")
                {
                    app.Choose("Tools","模拟通信");
                    ViewShot(ui,"extensions-dependencies",capture);
                }
                if (page=="操作台")
                {
                    var settings=(StationEditor)desk.Shell.Find<Border>("StationSettings").Child!;
                    app.Click(settings.CancelKey);
                }
            }
            desk.Page="测试序列";
            desk.Refresh();
            desk.ShowCollaboration();
            var overlay=desk.Shell.Find<Border>("Collaboration");
            ViewShot(ui,"agent",capture);
            ui.Window.RequestResize(800,480);
            ViewShot(ui,"agent-compact",capture);
            ui.Window.RequestResize(1440,900);
            ui.WaitForIdle();
            app.Click(WorkflowPage.Tree(overlay).OfType<Button>().Single(b=>b.Text=="返回工作区"));
            Check(!overlay.Visible && desk._share==null,"close collaboration without starting a grant");
            desk.Shell.Find<TextBox>("ProjectName").Text="WF_产品检测方案_all";
            Check(ui.Window.RequestCloseAsync().Result.Outcome==CloseOutcome.Cancelled,"show dialog on unsaved changes");
            ui.WaitUntil(()=>desk.ClosePrompt!=null,"visible dialog");
            ViewShot(ui,"save",capture);
            var dialog=desk.ClosePrompt!;
            var actions=WorkflowPage.Tree(dialog.Content!).OfType<Button>().ToArray();
            Check(actions.Length==3 && actions.All(b=>b.WindowBounds.Bottom<=dialog.WindowBounds.Bottom &&
                b.HorizontalContentAlignment==Alignment.Center && b.WindowBounds.Height>=32) &&
                actions[0].WindowBounds.Right+36<actions[1].WindowBounds.X &&
                ui.Window.Context.FocusedControl==actions[2],"separate discard, default to save");
            ui.PressKey(Key.Escape);
            ui.WaitUntil(()=>desk.ClosePrompt==null,"Esc preserves the document");
            Check(!ui.Window.IsClosed && desk.Shell.Find<TextBox>("ProjectName").Text=="WF_产品检测方案_all","cancel keeps edits");
            void CloseDocument(string action)
            {
                ui.PressKey(Key.W, KeyModifiers.Ctrl);
                ui.WaitUntil(() => desk.ClosePrompt != null, "Ctrl+W prompts about the current project");
                app.Click(WorkflowPage.Tree(desk.ClosePrompt!.Content!).OfType<Button>().Single(b => b.Text == action));
                ui.WaitUntil(() => desk.ClosePrompt == null, "project prompt dismissed");
            }
            CloseDocument("取消");
            Check(desk.Shell.Find<TextBox>("ProjectName").Text=="WF_产品检测方案_all","cancel preserves name");
            CloseDocument("不保存关闭");
            Check(!ui.Window.IsClosed && desk.Project.Name == "Untitled" && desk.Project.Blocks.Length == 0 &&
                !desk.Shell.Find<Button>("Undo").IsEnabled, "discard resets project but keeps Studio");
            app.Button("Example");
            desk.Shell.Find<TextBox>("ProjectName").Text="CloseAndSave";
            CloseDocument("保存并关闭");
            Check(!ui.Window.IsClosed && desk.Project.Name == "Untitled" &&
                Directory.EnumerateFiles(root,"CloseAndSave.atevis", SearchOption.AllDirectories).Any(), "save on close");
            var path = Directory.EnumerateFiles(root, "CloseAndSave.atevis", SearchOption.AllDirectories).Single();
            desk.OpenInitialProject(path);
            var external = desk.Project with { TimeoutMinutes = 12 };
            var recovery = Path.Combine(root, "visual", "recovery");
            var otherSessions = Directory.GetFiles(recovery, "*.atevis").ToHashSet();
            desk.Edit(desk.Project with { TimeoutMinutes = 14 });
            var checkpoint = Directory.GetFiles(recovery, "*.atevis").Except(otherSessions).Single();
            external.Save(path);
            ui.PressKey(Key.W, KeyModifiers.Ctrl);
            ui.WaitUntil(() => desk.ClosePrompt != null, "close externally modified project");
            var original = desk.ClosePrompt!;
            app.Click(WorkflowPage.Tree(original.Content!).OfType<Button>().Single(b => b.Text == "保存并关闭"));
            ui.WaitUntil(() => desk.ClosePrompt != null && desk.ClosePrompt != original, "close retry after save failure");
            ui.PressKey(Key.Escape);
            ui.WaitUntil(() => desk.ClosePrompt == null, "cancel close after save failure");
            Check(desk.Project.TimeoutMinutes == 14 && Ate.Visual.VisualProject.Read(path).TimeoutMinutes == 12 &&
                File.Exists(checkpoint) && !ui.Window.IsClosed, "preserve local edits and external file on conflict");
            CloseDocument("不保存关闭");
            Check(otherSessions.SetEquals(Directory.GetFiles(recovery, "*.atevis")),
                "discard removes only the current recovery copy");
            app.Button("Example");
            ui.PressKey(Key.W, KeyModifiers.Ctrl);
            ui.WaitForIdle();
            Check(!ui.Window.IsClosed && desk.Project.Name == "Untitled" && desk.ClosePrompt == null, "close clean project");
            ui.Window.RequestResize(800,480);
            ui.WaitForIdle();
            Application.Current!.Theme=ConsoleBindings.StudioTheme(teal:true);
            var failed=new SavePrompt("退出前保存工程更改？","输出电压精度与温度漂移复核_长工程名称与多种测试条件_批次对照",
                "保存并退出",true,"文件已被外部修改，请另存为新文件。");
            var result=failed.Show(ui.Window);
            ViewShot(ui,"save-error",capture);
            Check(WorkflowPage.Tree(failed.Dialog.Content!).OfType<Button>().All(b=>b.WindowBounds.Bottom<480),
                "error leaves actions visible");
            ui.PressKey(Key.Escape);
            ui.WaitUntil(()=>result.IsCompleted,"dismiss error");
            Check(result.Result==SaveDecision.Cancel,"cancel save retry");
        }
        foreach (bool driver in new[]{false,true})
        {
            Control content=null!;
            using var ui=TestSession.Start("Studio",()=>
            {
                var dispatcher=Application.Current!.Dispatcher;
                return content=driver ? new DriverWorkspace(root,dispatcher,(_,_)=>null).Content
                    : new DeviceWorkspace(root,dispatcher,_=>null).Content;
            },1280,800,backend:BackendKind.Offscreen,initialize:app=>app.Theme=ConsoleBindings.StudioTheme());
            var name=driver?"driver":"device";
            ViewShot(ui,name,capture);
            ui.Window.RequestResize(800,480);
            ViewShot(ui,name+"-compact",capture);
            if (driver)
            {
                var chrome = WorkflowPage.Tree(content).OfType<WindowTitleBar>().Single();
                var title = chrome.WindowBounds;
                void CheckToolPage(string command)
                {
                    var button = WorkflowPage.Tree(content).OfType<Button>().Single(b => b.Name == command || b.Text == command);
                    Check(chrome.IsEffectivelyVisible && chrome.WindowBounds == title && title.Y == 0 &&
                        title.Height > 0 && button.IsEffectivelyVisible && button.WindowBounds.Y >= title.Bottom &&
                        button.WindowBounds.Right <= ui.Window.ClientSize.Width,
                        "driver page keeps window commands above " + command);
                }
                void Click(string id)
                {
                    var b=WorkflowPage.Tree(content).OfType<Button>().Single(b=>b.Name==id || b.Text==id);
                    var bounds=b.WindowBounds;
                    ui.ClickAt(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
                    ui.WaitForIdle();
                }
                Click("DriverCollaboration");
                CheckToolPage("返回驱动编辑器");
                ViewShot(ui,"driver-agent",capture);
                Click("返回驱动编辑器");
                Check(!WorkflowPage.Tree(content).OfType<Button>().Any(b=>b.Text=="返回驱动编辑器"),"return from driver collaboration");
                Click("DefineType");
                CheckToolPage("CloseType");
                Click("CloseType");
                CheckToolPage("OpenDriver");
            }
        }
        ScriptViews(Path.Combine(root,"script-layout"),capture);
        Console.WriteLine("Studio view layout, navigation and save dialog checks passed");
    }

    private static void ScriptViews(string root,bool capture)
    {
        using var studio=new StudioFixture(root,"",[],width:1440,height:900);
        var shell=studio.Shell;
        var model=studio.Model;
        var ui=studio.Session;
        var bench=shell.Find<BenchNavigator>("BenchMap");
        IEnumerable<Button> Keys() => WorkflowPage.Tree(bench).OfType<Button>();
        void Press(string name)
        {
            var button=Keys().SingleOrDefault(b=>b.Text==name || b.Name==name)
                ?? throw new InvalidOperationException(name+"  "+string.Join(", ",Keys().Select(k=>k.Text)));
            if (!name.StartsWith("BenchTab",StringComparison.Ordinal))
                WorkflowPage.Tree(bench).OfType<ScrollViewer>().First().BringIntoView(button);
            ui.WaitForIdle();
            var rect=button.WindowBounds;
            Check(rect.Height>=26 && rect.Width>25 && rect.Bottom<=bench.WindowBounds.Bottom+1,name+" "+rect);
            ui.ClickAt(rect.X+rect.Width/2,rect.Y+rect.Height/2);
            ui.WaitForIdle();
        }
        void Show(string id,string file)
        {
            Check(studio.Workspace.Activate(id).Succeeded,id);
            ViewShot(ui,file,capture);
        }
        ViewShot(ui,"script",capture);
        Check(Keys().Count(b=>b.Text.StartsWith("接线 "))==5,"device links and route tab");
        Press("接线 meter");
        Check(model.Routing && model.RouteDriver=="measure","open exact instrument");
        ViewShot(ui,"connections",capture);
        studio.Click("CloseKey",studio.Page("Inspector"));
        Press("BenchTab1");
        Press("测试项 纹波");
        Check(model.SpecName=="纹波" && studio.Page("SpecificationsView").Root.IsEffectivelyVisible,"open exact item");
        ViewShot(ui,"specifications",capture);
        var specs=studio.Page("SpecificationsView").Find<TabControl>("Tabs");
        specs.SelectedIndex=1;
        ViewShot(ui,"matrix",capture);
        specs.SelectedIndex=0;
        Press("BenchTab2");
        Check(Keys().Count(b=>b.Name?.StartsWith("TimelineStep")==true)==4,"timeline length");
        Press("main");
        Check(!Keys().Any(b=>b.Name=="TimelineStep2") && Keys().Any(b=>b.Name=="TimelineStep4"),"collapse only main");
        Press("main");
        Show("flow.js","script-steps");
        Press("TimelineStep3");
        Check(model.SequenceOpen && studio.Page("RecipeView").Find<TreeDataGrid<int>>("RecipeGrid").SelectedKey==3,
            "select exact sequence step");
        ViewShot(ui,"recipe",capture);
        studio.Click("CloseKey",studio.Page("RecipeView"));
        ViewShot(ui,"lab",capture);
        studio.Click("OpenSetup");
        var setup=studio.Page("SetupView");
        Check(setup.Root.IsEffectivelyVisible && model.BenchNominal=="5" && model.BenchProduct=="DC5","bench form");
        ViewShot(ui,"setup",capture);
        studio.Fill("Voltage","NaN",setup);
        studio.Click("Apply",setup);
        Check(!model.ScriptDirty && model.BenchNotice.Contains("标称电压"),"reject non-finite voltage");
        studio.Fill("Voltage","5.125",setup);
        studio.Click("Apply",setup);
        var changed=LabPlan.Parse(model.DocumentSource(3));
        Check(changed.Nominal==5.125 && changed.Sequence.SequenceEqual(Templates.Demo().Sequence)
            && model.ScriptDirty,"apply only setup fields");
        studio.Click("UndoKey");
        Check(!model.ScriptDirty && model.BenchNominal=="5","sync setup on undo");
        Show("@network","network");
        Show("@operator","operator");
        var designer=studio.Page("OperatorView");
        studio.Fill("ChecksInput","核对版本\n核对工位",designer);
        studio.Click("LayoutKey",designer);
        studio.Click("TileFirst",designer);
        ViewShot(ui,"operator-stages",capture);
        Check(designer.Find<OperationStrip>("Stages").Stages.Length==5 && model.SelectedSlot==0,"live preparation strip");
        studio.Click("TileFourth",designer);
        Check(model.ConsoleOrder=="DBCA" && model.SelectedSlot<0,"visual operator swap");
        Show("@review","review");
        Show("@instruments","instruments");
        studio.Click("SetupKey",studio.Page("InstrumentsView"));
        ViewShot(ui,"instrument-form",capture);
        studio.Click("BackKey",studio.Page("InstrumentsView"));
        Show("@variables","variables");
        Check(studio.Workspace.Activate("versions").Succeeded && studio.Workspace.Activate("toolbox").Succeeded,
            "version and snippet panes");
        Show("properties","script-tools");
        foreach(string id in new[]{"lab","output","debug"}) Check(studio.Workspace.Activate(id).Succeeded,id);
        model.OpenDocument(3);
        var demo=Templates.Demo();
        var nested=demo with {Sequence=[demo.Sequence[0],demo.Sequence[1] with {Group="main/电压/复测",Enabled=false},
            demo.Sequence[2],demo.Sequence[3] with {Group="main/电压/复测"}]};
        model.ScriptSource=nested.Text();
        ui.WaitForIdle();
        Check(Keys().Count(b=>b.Text=="复测")==2 && Keys().Any(b=>b.Name=="TimelineStep2" &&
            b.AccessibleName!.Contains("禁用")),"separate recurring branches and disabled step");
        model.ScriptSource="{";
        ui.WaitForIdle();
        Check(!Keys().Any(b=>b.Name=="TimelineStep1") && Keys().Any(b=>b.Text=="打开 lab.json"),
            "invalid draft never shows obsolete diagram");
        model.ScriptSource=demo.Text();
        ui.WaitForIdle();
        foreach(int width in new[]{1024,800})
        {
            ui.Window.RequestResize(width,width==800?480:600);
            ui.WaitForIdle();
            Press("BenchTab0");
            Show("driver.js","script-"+width);
            Press("BenchTab2");
            Press("TimelineStep2");
            Check(model.SequenceOpen,"small window step activation "+width);
            ViewShot(ui,"recipe-"+width,capture);
            studio.Click("CloseKey",studio.Page("RecipeView"));
        }
        ui.Window.RequestResize(1440,900);
        ui.WaitForIdle();
        Check(studio.Workspace.Activate("modules").Succeeded,"activate module navigator");
        ui.WaitForIdle();
        studio.Fill("ModulePath","lib/gain.js");
        studio.Click("AddFileKey");
        model.OpenDocument(0);
        const string reference="const gain = require('./lib/gain.js');";
        model.ScriptSource="// test module navigation\n"+reference+"\n"+model.ScriptSource;
        ui.WaitForIdle();
        studio.Click("DependenciesKey");
        var modules=shell.Find<ModuleNavigator>("ModuleLinks");
        var scroll=shell.Find<ScrollViewer>("ModuleScroll");
        void PressModule(string text)
        {
            var button=WorkflowPage.Tree(modules).OfType<Button>().First(b=>b.Text==text);
            scroll.BringIntoView(button);
            ui.WaitForIdle();
            var rect=button.WindowBounds;
            Check(rect.Width>30 && rect.Height>=24 && rect.Bottom<=scroll.WindowBounds.Bottom+1,"module button "+text);
            ui.ClickAt(rect.X+rect.Width/2,rect.Y+rect.Height/2);
            ui.WaitForIdle();
        }
        Check(WorkflowPage.Tree(modules).OfType<StudioUi.Wire>().Count()==1,"one resolved module link");
        ViewShot(ui,"modules",capture);
        PressModule("打开 lib/gain.js");
        Check(model.ActiveFile==4 && modules.Source!=null,"open imported module");
        PressModule("定位 driver.js 第 2 行");
        var editor=shell.Find<ScriptEditor>("Source0");
        Check(model.ActiveFile==0 && editor.Text.Substring(editor.SelectionStart,editor.SelectionLength).Trim()==reference,
            "select the actual require statement");
        model.ScriptSource+="\n";
        ui.WaitForIdle();
        Check(modules.Source==null && !WorkflowPage.Tree(modules).OfType<Button>().Any(),"discard stale module map");
    }
}
