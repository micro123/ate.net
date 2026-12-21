using Ate;
using Ate.Components;
using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;

internal static partial class VisualChecks
{
    internal static void DomainLibraries(string directory)
    {
        var source = ViewExamples.LoadSweep();
        var meter = ComponentAuthor.Extract(source,["test"],"bench.meter",1,"voltage","电压检查");
        var efficiency = EfficiencyLibrary.Create() with { Dependencies = [meter.Library.Pin()] };
        meter.Library.Save(Path.Combine(directory,"Meter.atelib"));
        efficiency.Save(Path.Combine(directory,"Efficiency.atelib"));
        meter.Apply(source).Reference(efficiency).Save(Path.Combine(directory,"Pure.atevis"));

        // A working legacy test extension in this assembly also imports the GUI. It cannot be a domain runtime.
        var pin = ExtensionStore.Stage(new PrivateOutputProbe(),Path.Combine(directory,"mixed"));
        var library = PrivateOutputProbe.Library(pin);
        library.Save(Path.Combine(directory,"Mixed.atelib"));
        var draft = new VisualProject("Mixed",[]).Reference(library);
        (draft with { Blocks=[ComponentAuthor.Instance(draft,library.Id,"sample","sample")] })
            .Save(Path.Combine(directory,"Mixed.atevis"));
    }

    internal static void DomainUi(string root, string studio, string runner, string headless, string history, string[] args)
    {
        var author = new DomainCatalog(studio,"Ate.Studio");
        var desktop = new DomainCatalog(runner,"Ate.Runner");
        var service = new DomainCatalog(headless,"Ate.Runner.Headless");
        var domain = author.Installed.Single();
        Check(domain.Designer != null && domain.Viewer != null && desktop.Installed.Single().Designer == null &&
            desktop.Installed.Single().Viewer == domain.Viewer && service.Installed.Single() is { Designer:null, Viewer:null },
            "desktop file selection");
        Check(new DomainCatalog(studio,"Ate.Runner").Error != null &&
            new DomainCatalog(runner,"Ate.Runner.Headless").Error != null, "wrong installation role");

        var archive = new RunArchive(history);
        var rows = archive.SearchAsync("").GetAwaiter().GetResult().Rows;
        var record = archive.ReadAsync(rows.Single(r => r.Station == "A").Key).GetAwaiter().GetResult();
        Check(record.IntegrityVerified && record.ReportVerified && record.Snapshot != null, "Headless archive");
        var project = record.Snapshot!;
        Check(project.Libraries!.Single().Pin == domain.Pin, "published library changed");
        string source = Path.Combine(root,"archived.atevis");
        project.Save(source);
        var prior = AppContext.GetData("Ate.ExtensionRoot");
        var loads = new List<string>();
        void Track(object? sender, AssemblyLoadEventArgs e)
        {
            if (e.LoadedAssembly.GetName().Name is { } name && name.StartsWith("Ate.Harmonics",StringComparison.Ordinal))
                lock (loads) loads.Add(name);
        }
        AppDomain.CurrentDomain.AssemblyLoad += Track;
        try
        {
            AppContext.SetData("Ate.ExtensionRoot",Path.Combine(studio,"extensions"));
            using (var app = new PcsWorkspace(root,new DesktopDomains(author)))
            {
                app.Page("工程引用");
                var add = app.Panel("Tools").Children.OfType<Button>().Single(b => b.AccessibleName=="领域包 demo.audio");
                app.Click(add);
                Check(app.Desk.Project.Libraries?.Single().Pin == domain.Pin && loads.Count==0,
                    "reference without loading code " + app.Desk.Status);
                var preview = app.Desk.DesignCanvas!.View("ratio");
                Check(preview.Reading.WindowBounds.Height >= preview.Reading.FontSize,
                    "template reading must fit " + preview.Reading.WindowBounds);
                if (args.Contains("--capture")) app.Capture("domain-library");
                app.Button("Undo");
                Check(app.Desk.Project.Libraries==null,"undo installed reference");
                app.Open(source);
                app.Desk.Select("analysis");
                app.Ui.WaitForIdle();
                var inspector = app.Panel("Inspector");
                var order = inspector.Children.OfType<Border>().Select(c => c.Child).OfType<NumericUpDown>().Single();
                Check(order.Value == 8 && loads.Contains("Ate.Harmonics.Designer"),"designer loaded on demand");
                app.View("Inspector").BringIntoView(order);
                app.Ui.WaitForIdle();
                var box = order.WindowBounds;
                app.Ui.ClickAt(box.Right-12,box.Y+box.Height/4);
                app.Ui.WaitForIdle();
                if (args.Contains("--capture")) app.Capture("domain-editor");
                app.Choose("Inspector","应用实例参数");
                Check(app.Desk.Project.Blocks.Single(b=>b.Id=="analysis").Component!.Inputs
                    .Single(i=>i.Key=="orders").Value!.Number==9, "custom parameter applied " + app.Desk.Status);
                app.Button("Undo");
                Check(app.Desk.Project.Digest()==project.Digest(),"editor undo");
                app.Page("工程引用");
                app.Choose("Inspector","领域工作区");
                var workspace=app.Panel("Inspector").Children.OfType<Panel>()
                    .SelectMany(p=>p.Children.OfType<NumericUpDown>()).Single();
                workspace.Value=10;
                app.Choose("Inspector","应用领域参数");
                Check(app.Desk.Project.Blocks.Single(b=>b.Id=="analysis").Component!.Inputs
                    .Single(i=>i.Key=="orders").Value!.Number==10,"domain workspace edits only declared settings");
                app.Button("Undo");
                Check(app.Desk.Project.Digest()==project.Digest(),"domain workspace undo");
            }
            // The same archived project remains editable if the Studio-only module is missing.
            string incomplete = Path.Combine(root,"incomplete");
            var missing = Path.Combine(incomplete,"domains");
            Directory.CreateDirectory(missing);
            foreach (string file in Directory.GetFiles(Path.Combine(studio,"domains")))
                if (Path.GetFileName(file) != domain.Designer + ".dll") File.Copy(file,Path.Combine(missing,Path.GetFileName(file)));
            using (var app = new PcsWorkspace(root,new DesktopDomains(new DomainCatalog(incomplete,"Ate.Studio"))))
            {
                app.Open(source);
                app.Desk.Select("analysis");
                app.Ui.WaitForIdle();
                var inspector = app.Panel("Inspector");
                var plain = inspector.Children.OfType<TextBox>().Single(t => t.AccessibleName == "orders");
                Check(plain.Text == "8" && inspector.Children.OfType<TextBlock>()
                    .Any(t => t.Text.Contains("专用编辑器不可用")), "editor fallback preserves value and explains why");
                plain.Text = "33";
                app.Choose("Inspector","应用实例参数");
                Check(app.Desk.Project.Digest() == project.Digest(),"invalid fallback value blocked");
            }
            // Historical values must remain usable when the runtime registration is absent.
            AppContext.SetData("Ate.ExtensionRoot",Path.Combine(root,"absent"));
            var frame = VisualOutputs.History(record);
            var page = project.Display!.Pages.Single();
            var ports = OutputCatalog.For(project);
            void Render(DesktopDomains modules,bool custom,bool failure=false)
            {
                OutputCanvas canvas = null!;
                using var ui = TestSession.Start("谐波",() => canvas = new(page,ports,domains:modules),
                    1080,680,backend:BackendKind.Offscreen,initialize:a=>a.Theme=Ate.Runner.RunnerTheme.Value);
                using var lifetime = canvas;
                canvas.Show(frame,"A");
                Loaded(ui,()=>!canvas.Loading);
                var pane = canvas.View("audio_bins");
                Check(pane.DomainContent.Visible == custom && pane.SwitchViewer.Visible == custom,
                    "viewer availability " + pane.Text);
                if (custom)
                {
                    Check(pane.DomainContent.Child?.AccessibleName?.Contains("H1")==true,"harmonics at cursor");
                    var area = pane.DomainContent.WindowBounds;
                    ui.ClickAt(area.X+area.Width*.6f,area.Y+area.Height/2);
                    ui.WaitForIdle();
                    Check(pane.DomainContent.Child?.AccessibleName?.Contains("H5")==true,"bar selection");
                    if (args.Contains("--capture")) OutputPicture(ui,"domain-spectrum");
                    var button = pane.SwitchViewer.WindowBounds;
                    ui.ClickAt(button.X+button.Width/2,button.Y+button.Height/2);
                    ui.WaitForIdle();
                    Check(!pane.DomainContent.Visible,"return to table");
                }
                Check(pane.Keys.SequenceEqual(Enumerable.Range(1,8).Select(i=>"H"+i)),"public evidence fallback");
                if (failure) Check(pane.Text.Contains("专用视图不可用"),"damaged viewer warning");
                if (custom)
                {
                    pane.ToggleViewer();
                    canvas.Locate("audio_bins",["H5"]);
                    Check(!pane.DomainContent.Visible && !pane.SwitchViewer.Visible && pane.Keys.SequenceEqual(["H5"]),
                        "locate a specific row even with a specialized viewer");
                    canvas.Locate("audio_bins",null);
                    Check(pane.DomainContent.Visible,"return to viewer after locating a specific row");
                    canvas.Show(new OutputFrame(Guid.NewGuid(),[]),"A");
                    Check(!pane.DomainContent.Visible && pane.Text.Contains("等待数据"),"no stale viewer data");
                }
            }
            var modules = new DesktopDomains(desktop);
            Render(modules,true);
            Render(new DesktopDomains(service),false);
            var mismatch = ports.Single(p=>p.Instance=="analysis" && p.Output=="spectrum");
            // A component table that drives another widget must keep its native row selector.
            var linked = new ViewPage("linked","联动",[
                page.Views.Single(v=>v.Id=="audio_bins") with { Bounds = new(0,0,12,5) },
                PageView.Create("freq","频率",mismatch,ViewSelection.For(mismatch,"frequency",
                    rows:[new("","audio_bins")]),0,5,"reading",12,3)]);
            {
                OutputCanvas canvas = null!;
                using var ui = TestSession.Start("联动",() => canvas = new(linked,ports,domains:modules),
                    1080,680,backend:BackendKind.Offscreen,initialize:a=>a.Theme=Ate.Runner.RunnerTheme.Value);
                using var lifetime = canvas;
                canvas.Show(frame,"A");
                var table = canvas.View("audio_bins");
                Check(!table.DomainContent.Visible && !table.SwitchViewer.Visible,"linked table preserved");
                table.SelectRow("H5");
                Check(canvas.View("freq").Text.Contains("250 Hz"),"select harmonic to update linked reading");
            }
            Check(modules.CreateView(mismatch with { Library=domain.Pin with { Version=2 } },
                page.Views.Single(v=>v.Id=="audio_bins"))==null,"never borrow another domain version");
            string broken = Path.Combine(root,"broken");
            Directory.CreateDirectory(Path.Combine(broken,"domains"));
            foreach (string file in Directory.GetFiles(Path.Combine(runner,"domains")))
                File.Copy(file,Path.Combine(broken,"domains",Path.GetFileName(file)));
            File.AppendAllText(Path.Combine(broken,"domains",domain.Viewer+".dll"),"damaged");
            Render(new DesktopDomains(new DomainCatalog(broken,"Ate.Runner")),false,true);
            Check(loads.Count(x=>x=="Ate.Harmonics.Viewer")==1 && loads.Count(x=>x=="Ate.Harmonics.Designer")==1 &&
                !loads.Contains("Ate.Harmonics"),"no algorithm execution while editing or reviewing");
            Console.WriteLine("Studio domain reference, input and undo, Headless archive, interactive viewer and fallback passed");
        }
        finally
        {
            AppContext.SetData("Ate.ExtensionRoot",prior);
            AppDomain.CurrentDomain.AssemblyLoad -= Track;
        }
    }
}
