using Ate;
using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    internal static void DesignPages(string root,string[] args)
    {
        using var app = new PcsWorkspace(root);
        var desk = app.Desk;
        var ui = app.Ui;
        void Pump() => ui.WaitForIdle();
        void Shot(string name)
        {
            if (args.Contains("--capture")) OutputPicture(ui,"studio-"+name);
        }
        void Wait()
        {
            Check(desk.Pending.Wait(20000),"Studio job timeout");
            Pump();
        }
        ViewPage Page() => desk.Project.Display!.Pages[desk.Designer!.Pages.SelectedIndex];
        Button Option(string name) => ((Panel)app.Panel("Tools").Children.OfType<Border>().Single(b => b.Child is Panel).Child!)
            .Children.OfType<Button>().Single(b => b.Text.Contains(name));
        void Drag(Control from,float x,float y)
        {
            app.View("Tools").BringIntoView(from);
            Pump();
            var a = from.WindowBounds;
            var b = desk.DesignCanvas!.WindowBounds;
            ui.Drag(a.X+a.Width/2,a.Y+a.Height/2,b.X+b.Width*x,b.Y+b.Height*y,steps:10);
            Pump();
        }
        app.Button("Example");
        app.Page("视图设计");
        Check(desk.Project.Schema == 1 && desk.DesignCanvas != null,"visiting editor never upgrades");
        Shot("empty");
        Drag(Option("趋势图"),.25f,.3f);
        Check(desk.Project.Display != null && Page().Views is [{ View:"trend" }],"drag into grid " + desk.Status);
        var trend = Page().Views.Single();
        var grip = desk.DesignCanvas!.View(trend.Id).DesignHandle;
        Check(ui.Context.TryFocus(grip),"keyboard focus");
        ui.PressKey(Key.Right);
        Pump();
        Check(Page().Views[0].Bounds.X == trend.Bounds.X+1,"move by key " + desk.Status);
        ui.PressKey(Key.Down,KeyModifiers.Shift);
        Pump();
        Check(Page().Views[0].Bounds.Height == trend.Bounds.Height+1,"keyboard resize " + desk.Status);
        app.Button("Undo");
        Check(Page().Views[0].Bounds.Height == trend.Bounds.Height,"undo resize");
        app.Button("Redo");
        var read = Option("数值读数");
        app.View("Tools").BringIntoView(read);
        app.Click(read);
        Check(Page().Views.Length == 2 && Page().Views[1].Binding.Source == trend.Binding.Source,"click to bind same source");
        var props = app.Panel("Inspector");
        var mode = props.Children.OfType<ComboBox>().Single(c => c.AccessibleName == "基础视图");
        mode.SelectedIndex = ViewCatalog.Choices(OutputType.Readings("V",new(4.95,5.05))).ToList().FindIndex(m => m.Key == "cursor");
        app.Choose("Inspector","应用视图");
        Check(Page().Views[1].View == "cursor","switch compatible view " + desk.Status);
        app.Click(desk.Designer!.Validate);
        Check(desk.Status.Contains("绑定检查通过"),"check bindings " + desk.Status);
        app.Click(desk.Designer!.Group);
        foreach (var check in app.Panel("Inspector").Children.OfType<CheckBox>()) check.IsChecked=true;
        app.Choose("Inspector","保存为工程模板");
        Check(desk.Project.Display!.Templates is [{ Inputs.Length:1, Views.Length:2 }],"template save " + desk.Status);
        app.Click(desk.Designer!.AddPage);
        app.Click(desk.Designer!.Group);
        app.Choose("Inspector","插入模板");
        Check(Page().Views.Length == 2 && Page().Views.All(v => v.Origin != null),"insert local group " + desk.Status);
        app.Button("Run");
        Wait();
        Check(desk.Designer!.Preview.SelectedIndex == 3 && desk.DesignCanvas != null,"last verified result " + desk.Status);
        Loaded(ui,() => !desk.DesignCanvas!.Loading);
        Check(desk.DesignCanvas!.View(Page().Views[1].Id).Reading.Text.Contains("4.98"),"actual voltage preview " + desk.DesignCanvas.View(Page().Views[1].Id).Text + " " + desk.Status + " " + Page().Views[1].Binding);
        app.Button("Publish");
        Wait();
        Check(desk.LastPackage != null && RunPackage.Open(desk.LastPackage).Visual!.Display!.Pages.Length == 2,
            "publish editor snapshot " + desk.Status);
        var archive = new RunArchive(root);
        var record = archive.ReadAsync(archive.SearchAsync(desk.Project.Name).Result.Rows.First().Key).Result;
        app.Page("运行历史");
        desk.ShowArchivedPages(record);
        Pump();
        Check(desk.ArchivedDeck!.Conclusion.Contains("历史回放") && !desk.Shell.Find<Button>("Run").IsEnabled,
            "archived page is read-only");
        desk.ShowArchivedPages(record,true);
        Pump();
        Check(desk.ArchivedDeck!.Canvas!.Page.Id.StartsWith("raw"),"raw archived fields");
        app.Page("产品模板");
        app.Choose("Board","负载扫描 · 多工位视图");
        desk.Designer!.Pages.SelectedIndex=1;
        Pump();
        Loaded(ui,() => !desk.DesignCanvas!.Loading);
        foreach (int width in new[] {1440,1024})
        {
            ui.Window.RequestResize(width,width == 1440 ? 900 : 600);
            Pump();
            var s = desk.Designer!;
            Check(s.Preview.WindowBounds.Width > 62 && s.Workspace.WindowBounds.Height > 140 &&
                s.Summary.WindowBounds.Bottom <= s.WindowBounds.Bottom && s.Validate.WindowBounds.Right <= s.WindowBounds.Right,
                "designer toolbar and summary " + width + " " + s.WindowBounds);
            var gauge = desk.DesignCanvas!.View("latest");
            var label = gauge.Instrument.Value;
            var face = label.Font ?? ui.Window.Application.Theme!.FontAtScale(1)!;
            var font = face.AtScale(ui.Window.Scale * label.FontSize!.Value / face.PixelSize);
            var measured = SimpleSharp.Gui.Text.TextLayout.Create(font, label.Text, float.PositiveInfinity, scale:ui.Window.Scale);
            Check(gauge.Instrument.Visible && label.Text.EndsWith(" V") &&
                measured.Width <= label.Bounds.Width && gauge.DesignHandle.WindowBounds.Right <= gauge.Instrument.Title.WindowBounds.X,
                $"gauge title and value at {width}: {label.Text} needs {measured.Width}, has {label.Bounds.Width}");
            Shot(width.ToString());
        }
        ui.Window.RequestResize(1440,900);
        app.Page("产品模板");
        app.Choose("Board","PCS · 效率组件与功率趋势");
        app.Click(desk.Designer!.AddPage);
        TreeView<string> Fields() => app.Panel("Tools").Children.OfType<TreeView<string>>().Single();
        void DragField(string key,float x,float y)
        {
            var tree=Fields();
            app.View("Tools").BringIntoView(tree);
            tree.SetExpanded(".",true);
            tree.SetExpanded(".cases",true);
            tree.SelectedKey="."+key;
            tree.ScrollIntoView(tree.SelectedIndex);
            Pump();
            var row=(ContainerControl)tree.GetRealizedItem(tree.SelectedIndex)!;
            // Drag a field that wasn't already selected, including a leaf far down the scrolled tree.
            tree.SelectedKey=key=="" ? ".chargeMax" : ".";
            Drag(row.Children.Single(),x,y);
        }
        DragField("",.25f,.25f);
        Check(Page().Views is [{View:"record"}],"drag entire record "+desk.Status);
        app.Button("Undo");
        DragField("cases",.28f,.25f);
        Check(Page().Views is [{View:"table"}],"drag table "+desk.Status);
        DragField("cases.Pdc",.32f,.77f);
        Check(Page().Views.Length==2 && Page().Views[1].View=="trend" &&
            Page().Views[1].Binding.Rows!.Single().SelectedBy==Page().Views[0].Id,
            "drop field as linked trend "+desk.Status);
        var fields=Fields();
        fields.SelectedKey=".chargeMax";
        Check(ui.Context.TryFocus(fields),"focus output tree");
        ui.PressKey(Key.Enter);
        Pump();
        Check(Page().Views.Length==3 && Page().Views[^1].Binding.Field=="chargeMax" && Page().Views[^1].View=="reading",
            "activate default field by keyboard "+desk.Status);
        Shot("field-drop");
        Console.WriteLine("Studio drag, keyboard, view switching, templates, live simulation, publish, replay and compact layout passed");
    }
}
