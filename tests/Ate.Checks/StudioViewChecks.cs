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

    internal static void StudioViews(string root,bool capture)
    {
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
                void Click(string id)
                {
                    var b=WorkflowPage.Tree(content).OfType<Button>().Single(b=>b.Name==id || b.Text==id);
                    var bounds=b.WindowBounds;
                    ui.ClickAt(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
                    ui.WaitForIdle();
                }
                Click("DriverCollaboration");
                ViewShot(ui,"driver-agent",capture);
                Click("返回驱动编辑器");
                Check(!WorkflowPage.Tree(content).OfType<Button>().Any(b=>b.Text=="返回驱动编辑器"),"return from driver collaboration");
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
