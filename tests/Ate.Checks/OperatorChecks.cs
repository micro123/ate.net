using System.Diagnostics;
using System.Text.Json;
using Ate;
using Ate.Runner;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static class OperatorChecks
{
    private static void Check(bool value, string error)
    {
        if (!value) throw new InvalidOperationException("Operator: " + error);
    }

    private static void Design(string studio, string package, string output, string[] args)
    {
        using var ui = new StudioFixture(studio, output, args, width:1920, height:1080);
        var model = ui.Model;
        model.ProjectName = "OperatorTemplate";
        ui.Session.PressKey(Key.N, KeyModifiers.Ctrl | KeyModifiers.Alt);
        ui.Session.WaitForIdle();
        model.ScriptSource = Templates.Sdk().Flow.Replace("delayMs: 20, timeoutMs: 1500",
            "delayMs: serial.includes('SLOW') ? 5000 : 20, timeoutMs: 6500")
            .Replace("const dc =", "if (serial.endsWith('BADB')) throw new Error('simulated fault'); const dc =");
        ui.Session.PressKey(Key.O, KeyModifiers.Ctrl | KeyModifiers.Alt);
        ui.Session.WaitForIdle();
        var panel = ui.Page("OperatorView");
        void Click(string id) => ui.Click(id, panel);
        ui.Fill("CaptionInput", "电源模拟板 · 终测", panel);
        ui.Fill("LaunchInput", "开始终测", panel);
        ui.Fill("PrefixInput", "SN-", panel);
        ui.Fill("ChecksInput", "核对版本\n核对工位", panel);
        Click("LayoutKey");
        Click("UniqueKey");
        Click("ReviewKey");
        Click("TileFirst");
        Click("TileFourth");
        Check(model.ConsoleOrder == "DBCA", "swap");
        var original = model.DocumentSource(3);
        ui.Fill("OrderInput", "DBCD", panel);
        Click("ApplyKey");
        Check(model.DocumentSource(3) == original && model.ConsoleHint.Contains("顺序"), model.ConsoleHint);
        ui.Fill("OrderInput", "DBCA", panel);
        Click("ApplyKey");
        var plan = LabPlan.Parse(model.DocumentSource(3)).Operator;
        Check(plan is { Layout:"tiles", Order:"DBCA", Unique:true, Prefix:"SN-", Review:true, Checks.Length:2 },
            model.ConsoleHint + model.ScriptStatus);
        ui.Capture("studio-operator");
        Click("RestoreKey");
        Check(LabPlan.Parse(model.DocumentSource(3)).Operator == null, "reset");
        ui.Click("UndoKey");
        Check(LabPlan.Parse(model.DocumentSource(3)).Operator?.Order == "DBCA", "undo layout");
        ui.Click("SaveKey");
        ui.Click("PublishKey");
        ui.Wait();
        model.ChoosePackagePath = _ => package;
        ui.Click("ExportKey");
        Check(File.Exists(package), model.ScriptOutput + model.ScriptStatus);
        Check(RunPackage.Open(package).Operation is { Layout:"tiles", Checks.Length:2, StartLabel:"开始终测" }, "freeze");
    }

    private static void ConsoleUi(string storage, string package, string output, string[] args, bool narrow)
    {
        RunnerModel model = null!;
        RunnerWindow view = null!;
        bool real = args.Contains("--win32");
        using var session = TestSession.Start("Runner", () =>
        {
            model = new(Application.Current!.Dispatcher, storage);
            view = new(model);
            return view.Root;
        }, narrow ? 800 : 1280, narrow ? 480 : 720, backend: real ? BackendKind.Win32 : BackendKind.Offscreen,
            initialize: app => app.Theme = RunnerTheme.Value);
        if (real && !narrow)
        {
            var window = session.Window;
            if (!window.TryGetScreenGeometry(out var screen) ||
                !window.TrySetScreenBounds(new(screen.WorkArea.X + 42, screen.WorkArea.Y + 66, 1920, 1080))) throw new Exception("1080p");
            session.WaitForIdle();
            Check(window.PixelSize is { Width:1920, Height:1080 }, "Runner physical dimensions");
        }
        using var controls = view;
        using var bindings = new RunnerBindings(session.Window, view);
        session.WaitForIdle();
        void Capture(string name)
        {
            if (!args.Contains("--capture")) return;
            var pixels = session.Window.PixelSize;
            using var target = File.Create(Path.Combine(output, name + ".png"));
            PngImage.Write(target, (int)pixels.Width, (int)pixels.Height, session.Screenshot());
        }
        int touch = 0;
        void Tap(Control control)
        {
            var b = control.WindowBounds;
            Check(b.Height >= 44 && b.Width >= 44 && control.IsEffectivelyEnabled && control.IsEffectivelyVisible &&
                 b.X >= 0 && b.Y >= 0 && b.Right <= session.Window.ClientSize.Width + 1 && b.Bottom <= session.Window.ClientSize.Height + 1,
                control.GetType().Name + " invalid hit target " + b);
            Point point = new(b.X + b.Width / 2, b.Y + b.Height / 2);
            session.Touch(++touch, TouchPhase.Down, point);
            session.Touch(touch, TouchPhase.Up, point);
            session.WaitForIdle();
        }
        void Button(string id) => Tap(view.Find<Button>(id));
        TextBox Input(char station) => bindings.Input(station.ToString());
        model.SelectPackage = () => package;
        Button("BrowseKey");
        Check(model.Loaded && model.NeedsCheck && model.StartText == "开始终测" && model.Caption.Contains("终测") && !Directory.Exists(storage),
            "load only " + model.Status);
        var first = Input('D').WindowBounds;
        Check(first.X < Input('B').WindowBounds.X && first.Y == Input('B').WindowBounds.Y &&
            first.Y < Input('C').WindowBounds.Y && Input('C').WindowBounds.X < Input('A').WindowBounds.X, "tile order");
        Check("ABCD".All(s => Input(s).WindowBounds.Height >= 44), "editor size");
        Tap(Input('D'));
        Check(session.Window.VirtualKeyboard.State.IsVisible, "touch keyboard");
        var keyboard = session.Window.VirtualKeyboard.State.Bounds;
        Check(keyboard.Intersect(first).IsEmpty, "editor obscured by keyboard");
        Capture(narrow ? "runner-keyboard-compact" : "runner-keyboard");
        session.Touch(++touch, TouchPhase.Down, new(keyboard.X + 26, keyboard.Y + 26));
        session.Touch(touch, TouchPhase.Up, new(keyboard.X + 26, keyboard.Y + 26));
        session.WaitForIdle();
        Check(model["D"].Serial == "Q", "on-screen key commits");
        session.Window.VirtualKeyboard.Hide();
        Input('D').Select(0, 1);
        foreach (char station in "DBCA")
        {
            var input = Input(station);
            Check(ReferenceEquals(session.Window.Context.FocusedControl, input), "scanner focus " + station);
            input.InsertText("SN-GUI" + station);
            session.PressKey(Key.Enter);
            session.WaitForIdle();
        }
        Check(!model.Running && model.Confirmed == 0 && model["D"].Serial == "SN-GUID", "scanner must not launch");
        model["C"].Serial = model["B"].Serial.ToLowerInvariant();
        Check(bindings.Cards["B"].Result.Text == "重号" && bindings.Cards["C"].Result.Text == "重号" &&
            bindings.Cards["A"].Result.Text != "重号", "mark both colliding serial numbers");
        Button("ConfirmKey");
        Check(model.Confirmed == 0 && !Directory.Exists(storage), "same-batch duplicate");
        model["C"].Serial = "SN-GUIC";
        Check(bindings.Cards["B"].Result.Text != "重号" && bindings.Cards["C"].Result.Text != "重号",
            "clear both duplicate indicators when corrected");
        Button("ConfirmKey");
        Check(model.Confirmed == 1 && model.Prompt.Contains("核对工位"), "first step");
        model["B"].Serial = "SN-GUIB2";
        Check(model.Confirmed == 0, "changing a serial invalidates preflight");
        Button("ConfirmKey");
        Button("ConfirmKey");
        Check(!model.NeedsCheck && !model.Running && !Directory.Exists(storage), "preflight does not start");
        Capture(narrow ? "runner-compact" : "runner-tiles");
        if (!narrow)
        {
            try
            {
                Button("StartKey");
                Check(model.Running && !Input('A').IsEffectivelyEnabled && !view.Find<Button>("BrowseKey").IsEffectivelyEnabled, "freeze");
                model.Load("invalid");
                var watch = Stopwatch.StartNew();
                while (model.Running && watch.Elapsed.TotalSeconds < 10) session.Pump(5);
                session.WaitForIdle();
                Check(model.Loaded && model.Finished && model["A"].State.Contains("合格") && model["D"].State.Contains("超限") &&
                    model.ReceiptPending && model.CanReport, $"desktop after {watch.ElapsedMilliseconds} ms: {model.Status}");
            }
            finally
            {
                // The temporary store must outlive the writer even on a
                // failed assertion. Otherwise cleanup hides the actual failure.
                model.Stop();
                model.Pending.GetAwaiter().GetResult();
            }
            var directory = model.LastDirectory!;
            Capture("runner-review");
            model.NextBatch();
            Check(model.Finished, "receipt required");
            Button("ReceiptKey");
            Check(File.Exists(Path.Combine(directory, "review.json")), "receipt");
            Button("NextKey");
            Check(!model.Finished && model.NeedsCheck && model["A"].Serial == "", "ready for next four");
        }
        model.Load(Path.Combine(Path.GetDirectoryName(package)!, "rows.atepkg"));
        session.WaitForIdle();
        Check(model.Loaded && model.Operation.Layout == "rows" && !model.NeedsCheck && model.Caption == OperatorPlan.Default.Caption &&
            Input('D').WindowBounds.Y > Input('C').WindowBounds.Y && Input('C').WindowBounds.Y > Input('B').WindowBounds.Y &&
            Input('B').WindowBounds.Y > Input('A').WindowBounds.Y, "reset to legacy rows");
        foreach (char station in "ABCD")
        {
            Tap(Input(station));
            Check(session.Window.VirtualKeyboard.State.IsVisible &&
                session.Window.VirtualKeyboard.State.Bounds.Intersect(Input(station).WindowBounds).IsEmpty,
                "row keyboard " + station + " " + Input(station).WindowBounds);
            session.Window.VirtualKeyboard.Hide();
        }
    }

    private static void Independent(string storage, string package)
    {
        var archive = new RunArchive(storage);
        var plan = RunPackage.Open(package);
        FrozenChecks.Batch(package, storage, "SN-TEST", true, 2);
        var rows = "ABCD".Select(s => new StationInput(s.ToString(), "SN-GO" + s)).ToArray();
        try { plan.RunAsync(storage, rows, default).GetAwaiter().GetResult(); throw new Exception("missing prompts"); }
        catch (InvalidOperationException) { }
        Check(!Directory.Exists(storage), "no data before admission");
        using (var client = new RunnerClient(storage))
        {
            var load = client.Load(package);
            Check(load is { Loaded:true, Running:false, Order:"DBCA", Layout:"tiles", Unique:true, Prefix:"SN-" } &&
                load.Digest == plan.Release.Digest, load.Status);
            client.Request("scan", serials:["SN-A","sn-a","SN-C","SN-D"], expected:false);
            client.Request("scan", serials:["A","B","C","D"], expected:false);
            client.Prepare("SN-STALE");
            var invalid = client.Request("scan", serials:["SN-A","SN-A","SN-A","SN-A"], expected:false);
            Check(invalid.Serials.All(s => s == "") && invalid.NeedsCheck, "failed rescan cleared");
            client.Request("start", expected:false);
            client.Scan("SN-GO");
            client.Request("start", expected:false);
            client.Request("confirm");
            client.Scan("SN-SLOW");
            client.Request("confirm");
            Check(!client.Request("start", expected:false).Running && !Directory.Exists(storage), "preflight");
            client.Request("confirm");
            client.Request("start");
            client.Load(package, expected:false);
            client.Request("scan", serials:["SN-A","SN-B","SN-C","SN-D"], expected:false);
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < 10)
            {
                if (Directory.Exists(storage) && Directory.EnumerateFiles(storage, "store.id", SearchOption.AllDirectories).Any()) break;
                Thread.Sleep(20);
            }
            Check(watch.Elapsed.TotalSeconds < 10 && client.Request("status").Running, "waiting for four stations");
            Thread.Sleep(300);
            watch.Restart();
            client.Request("cancel");
            var cancelled = client.Request("wait");
            watch.Stop();
            string cancelledState = $"{watch.ElapsedMilliseconds} ms, finished={cancelled.Finished}, " +
                $"receipt={cancelled.ReceiptPending}, {cancelled.Status} {string.Join(" | ",cancelled.States)}";
            Check(cancelled.Finished && cancelled.ReceiptPending && cancelled.Status.Contains("取消") &&
                cancelled.States.Length == 4 && cancelled.States.All(x => x.StartsWith("已取消", StringComparison.Ordinal)), "cancellation result: " + cancelledState);
            Check(watch.Elapsed.TotalSeconds < 3, "cancel to release exceeded 3 s: " + cancelledState);
            Console.WriteLine("Cancellation to release: " + cancelledState);
            client.Request("next", expected:false);
            client.Load(package, expected:false);
            client.Next();
            client.Prepare("SN-BAD");
            client.Request("start");
            var error = client.Request("wait");
            Check(error.States[1].StartsWith("异常") && error.States[0].StartsWith("合格") && error.ReceiptPending, error.Status);
            client.Next();
            watch.Restart();
            client.Prepare("SN-GO");
            client.Request("start");
            var done = client.Request("wait");
            Check(watch.Elapsed.TotalSeconds < 10 && done.States.Count(s => s.Contains("合格")) == 3 &&
                done.States[3].StartsWith("超限"), done.Status);
            Console.WriteLine($"New batch after error in {watch.ElapsedMilliseconds} ms");
            client.Next();
            foreach (var directory in new[] { cancelled.LastDirectory, error.LastDirectory, done.LastDirectory })
            {
                Check(directory != null && File.Exists(Path.Combine(directory, "review.json")), "review acknowledged");
                var admission = JsonSerializer.Deserialize<OperatorAdmission>(File.ReadAllBytes(Path.Combine(directory!, "operation.json")))!;
                Check(admission.Digest == plan.Release.Digest && admission.Confirmed.SequenceEqual(plan.Operation.Checks) &&
                    admission.Batch.ToString("N") == Path.GetFileName(directory), "admission");
            }
        }
        var index = archive.SearchAsync("").GetAwaiter().GetResult();
        Check(index.Rows.Length == 12 && index.Rows.Count(r => r.State == TestRunState.Cancelled) == 4 &&
            index.Rows.Count(r => r.State == TestRunState.Error) == 1 && index.Unavailable == 0, "history replay");
        using (var restart = new RunnerClient(storage))
        {
            restart.Load(package);
            foreach (var prefix in new[] { "sn-go", "SN-SLOW", "SN-BAD" })
            {
                restart.Prepare(prefix);
                restart.Request("start");
                var refusal = restart.Request("wait", expected:false);
                Check(!refusal.Finished && refusal.NeedsCheck && refusal.Status.Contains("先前已接纳"), refusal.Status);
            }
            restart.Prepare("SN-NEW");
            restart.Request("start");
            Check(restart.Request("wait").ReceiptPending, "restart batch");
            restart.Next();
        }
        Check(archive.SearchAsync("").Result.Rows.Length == 16, "rejected serial produced history");
        Console.WriteLine("Published session: ordered preflight, cancellation, exception, receipt, restart and serial ledger passed.");
    }

    private static void PlanChecks(string root)
    {
        var plan = OperatorPlan.Default;
        foreach (var bad in new[] { plan with { Order="AAAA" }, plan with { Schema=2 }, plan with { Layout="code" },
            plan with { Checks=["X","X"] }, plan with { Checks=["A","B","C","D","E"] }, plan with { Caption=" " },
            plan with { Prefix="not valid" }, plan with { StartLabel=new string('x', 11) } })
        {
            try { bad.Validate(); throw new Exception("Accepted bad plan"); }
            catch (InvalidDataException) { }
        }
        var sample = Templates.Example();
        var withOperator = sample with { Lab = (LabPlan.Blank with { Operator=plan }).Text() };
        var old = ScriptBench.RunAsync(root, sample, "A", "LEGACY").GetAwaiter().GetResult().Result;
        var changed = ScriptBench.RunAsync(root, withOperator, "A", "LEGACY").GetAwaiter().GetResult().Result;
        Check(old.State == TestRunState.Completed && changed.State == old.State &&
            ScriptBench.Measurements(old).SequenceEqual(ScriptBench.Measurements(changed)), "three-file exchange compatibility");
        string ledger = Path.Combine(root, "ledger");
        var input = "ABCD".Select(s => new StationInput(s.ToString(), "ONCE-" + s)).ToArray();
        var entry = new OperatorAdmission(Guid.NewGuid(), DateTimeOffset.UtcNow, "Serial", 1, sample.Digest(), input, []);
        int accepted = 0;
        Parallel.For(0, 4, i =>
        {
            try { (entry with { Batch = Guid.NewGuid() }).Reserve(ledger); Interlocked.Increment(ref accepted); }
            catch (Exception error) when (error is IOException or ArgumentException) { }
        });
        Check(accepted == 1, "exclusive admission");
        string file = Directory.GetFiles(Path.Combine(ledger, "admissions")).Single();
        File.AppendAllText(file, "partial");
        try { entry.Reserve(ledger); throw new Exception("torn ledger"); }
        catch (InvalidDataException) { }
    }

    public static void Run(string root, string output, string[] args)
    {
        var studio = Path.Combine(root, "studio");
        string package = Path.Combine(root, "console.atepkg");
        PlanChecks(Path.Combine(root, "checks"));
        Design(studio, package, output, args);
        using (var reopen = new StudioFixture(studio, output, args, lab:false))
        {
            reopen.Model.ProjectName = "OperatorTemplate";
            reopen.Click("OpenKey");
            Check(reopen.Model.ConsoleOrder == "DBCA" && reopen.Model.ConsoleChecks.Contains("核对工位"), "reopen layout");
        }
        Publisher.Publish(studio, "LegacyRows", 0, Templates.Example(), default);
        Publisher.Export(studio, "LegacyRows", 1, Path.Combine(root, "rows.atepkg"));
        Directory.Delete(studio, recursive:true);
        ConsoleUi(Path.Combine(root, "ui"), package, output, args, false);
        ConsoleUi(Path.Combine(root, "small"), package, output, args, true);
        if (args.Contains("--published")) Independent(Path.Combine(root, "runtime"), package);
    }
}
