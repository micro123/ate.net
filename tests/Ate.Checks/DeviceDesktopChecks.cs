using Ate;
using Ate.Controls;
using Ate.Runner;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class StationChecks
{
    internal static void DeviceDesktop(string root, string[] args)
    {
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "desk.atebench");
        var line = Path.Combine(root, "line.atestations");
        var studio = Path.Combine(root, "studio");
        File.WriteAllBytes(file, (BenchSettings.Default() with { Device = "input", Port = 5025 }).Save());
        var backend = args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen;
        VisualDesk desk = null!;
        string package;
        using (var ui = TestSession.Start("Studio · 设备工程", () =>
        {
            desk = new(studio, Application.Current!.Dispatcher) { ChooseBenchFile = () => file, ChooseStations = _ => line };
            return desk.Shell.Root;
        }, 1280, 820, backend, initialize: app => app.Theme = ConsoleBindings.StudioTheme()))
        {
            void Toolbar(string name) => Click(ui, desk.Shell.Find<Button>(name));
            Panel Panel(string name) => (Panel)desk.Shell.Find<ScrollViewer>(name).Content!;
            void Row(string panel, string text) => Click(ui, Panel(panel).Children.OfType<Button>().Single(b => b.Text == text));
            desk.Page = "产品模板";
            desk.Refresh();
            Row("Board", "从设备调试配置新建…");
            Check(desk.Project.DeviceRoles?.Single().Id == "input" && desk.Project.Blocks.Length == 5, desk.Status);
            File.Delete(file);
            var properties = Panel("Inspector");
            var fields = properties.Children.OfType<TextBox>().ToArray();
            fields[0].Text = "输入电压";
            fields[1].Text = "31";
            Toolbar("Save");
            Check(desk.Status.Contains("30") && desk.Project.Blocks[0].Value == 5, "parameter validation " + desk.Status);
            fields[1].Text = "5";
            Toolbar("Save");
            var project = Path.Combine(studio, "visual", "SourceCheck.atevis");
            Check(VisualProject.Read(project).Blocks[0].Title == "输入电压", desk.Status);
            Toolbar("New");
            desk.Choose = () => project;
            Toolbar("Open");
            Check(desk.Project.Schema == 3 && desk.Selected == "set", "reopen " + desk.Status);
            Row("Inspector", "工位与仪器…");
            var host = desk.Shell.Find<Border>("StationSettings");
            var form = (StationEditor)host.Child!;
            form.CountInput.Text = "2";
            Click(ui, form.Generate);
            Click(ui, form.Sequential);
            var rows = (Grid)form.Rows.Content!;
            Check(rows.Children.Count == 2 && !form.Access.IsEnabled, "device requires exclusive access");
            var first = (Grid)rows.Children[0];
            Check(first.WindowBounds.Bottom <= rows.Children[1].WindowBounds.Y && first.WindowBounds.Height > 0,
                "each station has a visible, non-overlapping row");
            ((ComboBox)first.Children[2]).SelectedIndex = 1;
            ((TextBox)first.Children[3]).Text = "1500";
            Click(ui, form.Export);
            Check(File.Exists(line), form.Feedback.Text);
            var profile = StationProfile.Read(line);
            Check(profile.Mappings.Single(m => m.Ports.ContainsKey("S01")).Connection is { Transport:"uart", TimeoutMs:1500 }
                && profile.Mappings.Length == 2, "transport override");
            Click(ui, form.ApplyKey);
            Check(!host.Visible && desk.Station == "S01", desk.Status);
            try
            {
                Toolbar("Step");
                Until(ui, () => desk.Paused, () => desk.Status);
                Check(desk.Selected == "set", "first step");
                Toolbar("Step");
                Until(ui, () => desk.Paused && desk.Selected == "on", () => desk.Status);
                Check(desk.Shell.Find<Button>("Pause").Text == "继续", "resume action");
                Toolbar("Pause");
                Until(ui, () => !desk.Busy, () => desk.Status);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(desk.Status + " · " + e);
                if (desk.Busy) { Toolbar("Stop"); Until(ui, () => !desk.Busy, () => desk.Status); }
                throw;
            }
            Check(desk.Status.Contains("合格"), desk.Status);
            Toolbar("Publish");
            Until(ui, () => !desk.Busy, () => desk.Status);
            Check(desk.LastPackage != null && File.Exists(desk.LastPackage), desk.Status);
            package = desk.LastPackage!;
            Check(RunPackage.Open(package).Visual!.DeviceRoles!.Single().Link.Transport == "tcp", "station override leaked into package");
            Preview(ui, args, "studio");
        }
        RunnerModel model = null!;
        RunnerWindow view = null!;
        string storage = Path.Combine(root, "runner");
        using var runner = TestSession.Start("Runner · 设备工程", () =>
        {
            model = new(Application.Current!.Dispatcher, storage);
            view = new(model);
            return view.Root;
        }, 960, 600, backend, initialize: app => app.Theme = RunnerTheme.Value);
        using var bindings = new RunnerBindings(runner.Window, view);
        model.Load(package);
        model.ChooseStations = _ => line;
        void Button(string name) => Click(runner, view.Find<Button>(name + "Key"));
        Button("Settings");
        var settings = (StationEditor)view.Find<Border>("StationSettings").Child!;
        Click(runner, settings.Import);
        var station = (Grid)((Grid)settings.Rows.Content!).Children[0];
        Check(station.WindowBounds.Bottom <= ((Grid)settings.Rows.Content!).Children[1].WindowBounds.Y &&
            station.WindowBounds.Height > 0, "runner station rows");
        Check(((ComboBox)station.Children[2]).SelectedIndex == 1 && ((TextBox)station.Children[3]).Text == "1500", "runner transport");
        Preview(runner, args, "stations");
        Click(runner, settings.ApplyKey);
        Check(model.Ids.SequenceEqual(["S01", "S02"]), model.Status);
        Click(runner, bindings.Input("S01"));
        foreach (var id in model.ScanOrder)
        {
            bindings.Input(id).InsertText("SIM-" + id);
            runner.PressKey(Key.Enter);
            runner.WaitForIdle();
        }
        Button("Start");
        Until(runner, () => !model.AnyRunning, () => model.Status);
        Check(model.Finished && model.Ids.All(id => model[id].State.StartsWith("合格")) && model.LastDirectory != null,
            "desktop verdict " + model.Status);
        Preview(runner, args, "runner");
        var history = new RunArchive(storage);
        var runs = history.SearchAsync("").GetAwaiter().GetResult();
        Check(runs.Rows.Length == 2 && runs.Rows.All(r => r.Complete && r.Simulation), "runner archive");
        foreach (var row in runs.Rows)
        {
            var saved = history.ReadAsync(row.Key).GetAwaiter().GetResult();
            Check(saved.ReportVerified && saved.Run.Steps.First().Outputs["transport"].Text == (row.Station == "S01" ? "uart" : "tcp"),
                "effective wiring " + row.Station);
        }
        Console.WriteLine("Studio import, validation, save/reopen, step, publish · Runner window scan and mixed TCP/UART passed");
    }

    private static void Preview(TestSession ui, string[] args, string name)
    {
        if (!args.Contains("--preview-" + name)) return;
        ui.WaitForIdle();
        using var output = new MemoryStream();
        var pixels = ui.Window.PixelSize;
        PngImage.Write(output, (int)pixels.Width, (int)pixels.Height, ui.Screenshot());
        Console.WriteLine("PNG=" + Convert.ToBase64String(output.ToArray()));
    }
}
