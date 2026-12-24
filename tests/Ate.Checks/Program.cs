using System.Diagnostics;
using Ate;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.TestEngine;

// The GUI host check calls the real Runner entry point in process. Never switch audiences after installation.
if (args is ["--panel-owner", var panelRoot])
{
    PanelChecks.Owner(panelRoot).GetAwaiter().GetResult();
    return 0;
}
Ate.Simulation.SimulationRuntime.Install(runner: args.Contains("--gui-host"));
return DesktopThread.Run(() =>
{
    var output = Path.GetFullPath("build/validation");
    Directory.CreateDirectory(output);
    var root = Path.Combine(output, "simulation-" + Guid.NewGuid().ToString("N"));
    Environment.SetEnvironmentVariable("ATE_DEVICE_EXTENSION_ROOT", Path.Combine(root, "device-extensions"));
    try
    {
        if (args.Contains("--instrument-project")) { InstrumentProjectChecks.Run(root,output,args).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--signal-desktop")) { VisualChecks.SignalDesktop(root,args); return 0; }
        if (args.Contains("--extensions-program")) { ExtensionProgramChecks.Run(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--device-handover")) { StationChecks.DeviceHandover(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--composite-devices")) { StationChecks.CompositeDevices(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--composite-ui")) { StationChecks.CompositeUi(root,output,args); return 0; }
        if (args.Contains("--output-blocks")) { StationChecks.OutputBlocks(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--test-program")) { ProgramModelChecks.Run(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--program-ui")) { VisualChecks.ProgramUi(root,args); return 0; }
        if (args is ["--remote-desktop",var bind,var port,var target])
        { StationChecks.DesktopPeer(root,bind,int.Parse(port),target); return 0; }
        if (args is ["--remote-studio-ui" or "--remote-peer", ..]) { StationChecks.RemoteStudioUI(root, output, args); return 0; }
        if (args.Contains("--remote-runner-ui")) { StationChecks.RemoteRunnerUI(root, output, args); return 0; }
        if (args.Contains("--remote-debug")) { StationChecks.DebugRemote(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--remote")) { StationChecks.Remote(root).GetAwaiter().GetResult(); return 0; }
        if (args is ["--studio-mcp",var adapter]) { VisualChecks.StudioMcp(root,adapter).GetAwaiter().GetResult(); return 0; }
        if (args is ["--custom-mcp-http",var deviceAdapter])
        { VisualChecks.CustomMethod(root,deviceAdapter,true).GetAwaiter().GetResult(); return 0; }
        if (args is ["--studio-mcp-http",var httpAdapter])
        { VisualChecks.StudioMcpHttp(root,httpAdapter).GetAwaiter().GetResult(); return 0; }
        if (args is ["--studio-mcp-http-ui",..])
        { VisualChecks.HttpDesktop(root,args.Contains("--capture")); return 0; }
        if (args is ["--studio-mcp-http-python",var pythonAdapter])
        { VisualChecks.HttpPython(root,pythonAdapter).GetAwaiter().GetResult(); return 0; }
        if (args is ["--studio-mcp-http-codex",var codexAdapter,var cli])
        { VisualChecks.HttpCodex(root,codexAdapter,cli).GetAwaiter().GetResult(); return 0; }
        if (args is ["--workflow-temperature-http",var httpPath,var httpTemplate,var httpSource,..])
        {
            VisualChecks.TemperatureWorkflow(root,httpPath,httpTemplate,httpSource,http:true).GetAwaiter().GetResult();
            if (args.Contains("--studio")) VisualChecks.TemperaturePreview(root,httpTemplate,false);
            return 0;
        }
        if (args is ["--workflow",var workflowAdapter,..])
        { VisualChecks.Workflows(root,workflowAdapter,args); return 0; }
        if (args is ["--workflow-temperature",var clientPath,var templateFile,var sourceFile,..])
        {
            VisualChecks.TemperatureWorkflow(root,clientPath,templateFile,sourceFile).GetAwaiter().GetResult();
            if (args.Contains("--capture") || args.Contains("--studio"))
                VisualChecks.TemperaturePreview(root,templateFile,args.Contains("--capture"));
            return 0;
        }
        if (args is ["--verify-batch", var batchStorage])
        {
            VisualChecks.VerifyBatch(batchStorage).GetAwaiter().GetResult();
            return 0;
        }
        if (args.Contains("--test-data")) { VisualChecks.TestData(root); return 0; }
        if (args.Contains("--runner-core")) { StationChecks.Core(root); return 0; }
        if (args.Contains("--device-project")) { StationChecks.DeviceProject(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--custom-device-desktop")) { StationChecks.CustomDeviceDesktop(root,args); return 0; }
        if (args.Contains("--custom-devices")) { StationChecks.CustomDevices(root).GetAwaiter().GetResult(); return 0; }
        if (args is ["--driver-series", .. var runners]) { StationChecks.DriverSeries(root,runners).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--series-desktop")) { StationChecks.SeriesDesktop(root,args); return 0; }
        if (args.Contains("--device-module")) { StationChecks.DeviceModule(root).GetAwaiter().GetResult(); return 0; }
        if (args is ["--zus-scope", ..]) { ZusScopeChecks.Run(root, output, args); return 0; }
        if (args is ["--fy-direct", ..]) { FyDirectChecks.Run(root, output, args); return 0; }
        if (args.Contains("--standard-instruments")) { StationChecks.StandardInstruments(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--instrument-desktop")) { StationChecks.InstrumentDesktop(root, args); return 0; }
        if (args.Contains("--frame-protocols")) { StationChecks.FrameProtocols(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--driver-probe")) { StationChecks.DriverMethods(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--driver-desktop")) { StationChecks.DriverDesktop(root, args); return 0; }
        if (args.Contains("--device-system")) { StationChecks.DeviceSystem(root, args); return 0; }
        if (args.Contains("--device-desktop")) { StationChecks.DeviceDesktop(root, args); return 0; }
        if (args.Contains("--device-extensions")) { StationChecks.DeviceExtensions(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--extension-desktop")) { StationChecks.ExtensionDesktop(root, args); return 0; }
        if (args.Contains("--gui-host")) { GuiHostChecks.Run(root).GetAwaiter().GetResult(); return 0; }
        if (args is ["--panel-project"]) { PanelChecks.Project(root).GetAwaiter().GetResult(); return 0; }
        if (args is ["--panel-desktop", ..]) { StationChecks.PanelDesktop(root, args); return 0; }
        if (args is ["--panel-system", var panelFixture, ..])
        { PanelChecks.SystemRun(root, panelFixture, output, args.Contains("--preview-panel")).GetAwaiter().GetResult(); return 0; }
        if (args is ["--panel-pick", var previewFolder])
        { PanelChecks.Pick(previewFolder).GetAwaiter().GetResult(); return 0; }
        if (args is ["--panel-target", var installation, ..])
        { PanelChecks.Target(installation, output, args.Contains("--preview-panel")).GetAwaiter().GetResult(); return 0; }
        if (args is ["--power-source"]) { VoltageSourceChecks.Run(root).GetAwaiter().GetResult(); return 0; }
        if (args is ["--communication"]) { CommunicationChecks.Run(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--device-bench")) { DeviceWorkspaceChecks.Run(root, args); return 0; }
        if (args is ["--gui-zoom", var zoomAssembly]) { GuiHostChecks.RunZoomButton(root, zoomAssembly).GetAwaiter().GetResult(); return 0; }
        if (args is ["--gui-music-pick" or "--gui-music-tree" or "--gui-zoom-pick", var pickerAssembly])
        {
            try { GuiHostChecks.PickPreview(root, pickerAssembly, args[0] == "--gui-music-tree", args[0] == "--gui-zoom-pick").GetAwaiter().GetResult(); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
        }
        if (args is ["--gui-music", var musicAssembly, ..])
        {
            bool showWindow = args is [_, _, "--window"] or [_, _, "--window", "--plan-stdin"];
            if (args.Length != 2 && !showWindow) return 2;
            var screenshot = showWindow ? "music-search-window.png" : "music-search.png";
            GuiHostChecks.RunMusic(root, musicAssembly, Path.Combine(output, screenshot), showWindow,
                planFromInput: args.Length == 4).GetAwaiter().GetResult();
            return 0;
        }
        if (args.Contains("--stations")) { StationChecks.Run(root, output, args); return 0; }
        if (args.Contains("--desktop")) { VisualChecks.Desktop(root, output, args); VisualChecks.PlanEditor(root); return 0; }
        if (args is ["--plan-editor", ..])
        {
            var player = args.Skip(1).FirstOrDefault(a => a != "--capture");
            if (OperatingSystem.IsWindows() && player != null)
                GuiHostChecks.PickPreview(root, player, tree: false, zoom: false, verifyMusicPick: true).GetAwaiter().GetResult();
            VisualChecks.PlanEditor(root, player, args.Contains("--capture") ? output : null);
            return 0;
        }
        if (args.Contains("--studio-menu")) { VisualChecks.StudioMenu(root, args); return 0; }
        if (args.Contains("--visual-debug")) { VisualChecks.DebuggerUI(root, args.Contains("--capture")); return 0; }
        if (args.Contains("--studio-views")) { VisualChecks.StudioViews(root, args.Contains("--capture")); return 0; }
        if (args.Contains("--private-outputs")) { VisualChecks.PrivateOutputs(root); return 0; }
        if (args.Contains("--delivery-retry")) { ReportDeliveryChecks.Run(root).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--group-views")) { VisualChecks.ViewUpgrade(root,args); return 0; }
        if (args.Contains("--condition-ui")) { VisualChecks.ConditionAuthoring(root,args); return 0; }
        if (args.Contains("--component-delivery")) { VisualChecks.ComponentDelivery(root,args); return 0; }
        if (args.Contains("--inspection-runner")) { VisualChecks.InspectionRunner(root,args); return 0; }
        if (args.Contains("--inspection-ui")) { VisualChecks.InspectionWorkspace(root,args); return 0; }
        if (args.Contains("--inspection-matrix")) { VisualChecks.InspectionMatrix(root,args); return 0; }
        if (args.Contains("--inspections")) { VisualChecks.Inspections(root,args); return 0; }
        if (args is ["--domain-fixtures", var domainFolder]) { VisualChecks.DomainLibraries(domainFolder); return 0; }
        if (args is ["--domain-ui", var domainStudio, var domainRunner, var domainHeadless, var domainHistory, ..])
        {
            VisualChecks.DomainUi(root, domainStudio, domainRunner, domainHeadless, domainHistory, args);
            return 0;
        }
        if (args.Contains("--extensions")) { VisualChecks.Extensions(root,args); return 0; }
        if (args.Contains("--efficiency-ui")) { VisualChecks.EfficiencyWorkspace(root,args); return 0; }
        if (args.Contains("--efficiency")) { VisualChecks.Efficiency(root,args); return 0; }
        if (args.Contains("--library-ui")) { VisualChecks.LibraryWorkspace(root,args); return 0; }
        if (args.Contains("--components")) { VisualChecks.Components(root); return 0; }
        if (args.Contains("--long-waves")) { VisualChecks.LongWaves(root); return 0; }
        if (args.Contains("--designer")) { VisualChecks.DesignPages(root,args); return 0; }
        if (args.Contains("--pages")) { VisualChecks.Pages(root, args); return 0; }
        if (args.Contains("--outputs")) { VisualChecks.Outputs(root, args); return 0; }
        if (args is ["--visual-upgrade", var folder]) { VisualChecks.Upgrade(root, folder); return 0; }
        if (args.Contains("--visual")) { VisualChecks.Run(root, args); return 0; }
        if (args.Contains("--monitor")) { VisualChecks.Monitor(root, args); return 0; }
        if (args.Contains("--pcs")) { VisualChecks.Pcs(root, args); return 0; }
        if (args.Contains("--acceptance")) { ProductAcceptance.Run(root, output, args); return 0; }
        if (args.Contains("--product-trial")) { VirtualProduct.Trial(root); return 0; }
        if (args.Contains("--author-products"))
        {
            VirtualProduct.Author(Path.Combine(root, "studio"), Path.Combine(root, "packages"), output, args);
            return 0;
        }
        if (args.Contains("--deployment")) { DeploymentChecks.Run(root, args); return 0; }
        if (args.Contains("--plugins")) { PluginChecks.Run(root, output, args); return 0; }
        if (args.Contains("--operator")) { OperatorChecks.Run(root, output, args); return 0; }
        if (args.Contains("--reports")) { ReportChecks.Run(root, output, args); return 0; }
        if (args.Contains("--quality")) { QualityChecks.Run(root, output, args); return 0; }
        if (args.Contains("--signals")) { SignalChecks.Run(root, output, args); return 0; }
        if (args.Contains("--specifications")) { SpecificationChecks.Run(root, output, args); return 0; }
        if (args.Contains("--debugger")) { DebuggerChecks.Run(root, output, args); return 0; }
        if (args.Contains("--runner-review")) { ManagedChecks.Review(root, output, args); return 0; }
        if (args.Contains("--managed")) { ManagedChecks.Run(root, output, args); return 0; }
        if (args.Contains("--network")) { NetworkChecks.Run(root, output, args); return 0; }
        if (args.Contains("--instruments")) { InstrumentChecks.Run(root, output, args); return 0; }
        if (args.Contains("--sdk")) { SdkChecks.Run(root, args).GetAwaiter().GetResult(); return 0; }
        if (args.Contains("--variables")) { VariableChecks.Run(root, output, args); return 0; }
        if (args.Contains("--sequence")) { SequenceChecks.Run(root, output, args); return 0; }
        if (args.Contains("--modules")) { ModuleChecks.Run(root, args.Contains("--published")); return 0; }
        if (args.Contains("--products")) { ProductChecks.Run(root, output, args); return 0; }
        if (args.Contains("--platform")) { PlatformChecks.RunAsync(root).GetAwaiter().GetResult(); return 0; }
        if (!args.Contains("--only-cycles") && !args.Contains("--only-measurements"))
            ScriptChecks.RunAsync(Path.Combine(root, "scripts")).GetAwaiter().GetResult();
        if (args.Contains("--only-scripts")) return 0;
        if (!args.Contains("--only-cycles")) MeasurementChecks.RunAsync(Path.Combine(root, "metrics")).GetAwaiter().GetResult();
        if (args.Contains("--only-measurements")) return 0;
        if (args.Contains("--only-cycles") && !args.Any(a => a.StartsWith("--cycles=")))
            throw new ArgumentException("Specify --cycles=N with --only-cycles");
        if (!args.Contains("--only-cycles"))
        foreach (var (width, height) in new[] { (1920, 1080), (800, 480), (1024, 600), (1280, 720) }.Where(size => !args.Contains("--1080p") || size.Item1 == 1920))
        {
            ConsoleViewModel model = null!;
            OperatorConsole console = null!;
            using var session = TestSession.Start("ATE.NET", () =>
            {
                var app = Application.Current!;
                model = new(root, app.Dispatcher);
                console = new(model);
                return console.Root;
            }, width, height, backend: args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen, initialize: app => app.Theme = ConsoleTheme.Value);
            if (width == 1920)
            {
                var launch = ConsoleBindings.LaunchSize(session.Window.Application);
                Console.WriteLine($"Launch {launch}, window {session.Window.ClientSize}, pixels {session.Window.PixelSize}, scale {session.Window.Scale}");
                if (args.Contains("--physical"))
                {
                    Check(Math.Abs(launch.Width * session.Window.Scale - 1920) <= 2 &&
                        Math.Abs(launch.Height * session.Window.Scale - 1080) <= 2, "launch geometry on 1080p-capable display");
                    if (!session.Window.TryGetScreenGeometry(out var screen) ||
                        !session.Window.TrySetScreenBounds(new(screen.WorkArea.X + 40, screen.WorkArea.Y + 64, 1920, 1080)))
                        throw new Exception("Cannot set physical 1080p frame.");
                    session.WaitForIdle();
                    Console.WriteLine($"Physical frame {session.Window.ClientSize} / {session.Window.PixelSize}");
                    Check(session.Window.PixelSize is { Width: 1920, Height: 1080 }, "pixel geometry");
                }
            }
            using var bindings = ConsoleBindings.Attach(session.Window, console);
            int touch = 0;
            void Tap(float x, float y)
            {
                session.Touch(++touch, TouchPhase.Down, new(x, y));
                session.Touch(touch, TouchPhase.Up, new(x, y));
            }
            void Key(string name)
            {
                var rect = console.Find<Button>(name).WindowBounds;
                Check(rect.Width >= 44 && rect.Height >= 44 && rect.Y + rect.Height <= height, name + " " + rect);
                Tap(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            }
            void Save(string name)
            {
                if (!(args.Contains("--capture-studio") && name is "studio" or "sequence" or "breakpoint" or "lab" && width == 1920) && !args.Contains("--capture") && !(args.Contains("--capture-hd") && width == 1920) && !(args.Contains("--capture-limits") && name is "limits" or "verdicts")) return;
                using var file = File.Create(Path.Combine(output, name + "-" + width + ".png"));
                var pixels = session.Window.PixelSize;
                var buffer = session.Screenshot();
                Check(buffer.Length == (int)pixels.Width * (int)pixels.Height * 4, "capture size");
                PngImage.Write(file, (int)pixels.Width, (int)pixels.Height, buffer);
            }
            void WaitForCompletion()
            {
                var clock = Stopwatch.StartNew();
                while (model.Busy && clock.Elapsed < TimeSpan.FromSeconds(30)) session.Pump(5);
                session.WaitForIdle();
                Check(!model.Busy, "batch timed out");
            }
            session.WaitForIdle();
            Save("ready");
            var last = console.Find<ComponentHost>("RowD").MountedComponent!.Find<Button>("SerialKey").WindowBounds;
            Check(last.Height >= 44 && last.Width >= 44, "serial touch target");
            Tap(last.X + last.Width / 2, last.Y + last.Height / 2);
            session.WaitForIdle();
            Save("keyboard");
            var keyboard = session.Window.VirtualKeyboard.State;
            Check(model.EditorOpen && keyboard.IsVisible, "touch editor/keyboard");
            var save = console.Find<Button>("SaveKey").WindowBounds;
            Check(keyboard.Bounds.Y >= save.Y + save.Height, "keyboard obscures save");
            Tap(keyboard.Bounds.X + keyboard.Bounds.Width * 0.05f, keyboard.Bounds.Y + keyboard.Bounds.Height * 0.12f);
            Check(model.Draft == "1", "touch-only entry: " + model.Draft);
            Key("BackKey");
            Check(!model.EditorOpen && model.D.Serial == "SIM-000D", "discard edit");
            Tap(last.X + last.Width / 2, last.Y + last.Height / 2);
            model.Draft = "   ";
            Key("SaveKey");
            Check(model.EditorOpen && model.Warning.Length > 0, "empty serial");
            model.Draft = model.A.Serial;
            Key("SaveKey");
            Check(model.EditorOpen && model.Warning.Length > 0, "duplicate serial");
            model.Draft = "SN-004";
            Key("SaveKey");
            Check(!model.EditorOpen && model.D.Serial == "SN-004", "save serial");
            Check(!session.Window.VirtualKeyboard.State.IsVisible, "keyboard dismissed");

            foreach (bool fault in new[] { false, true })
            {
                if (fault) Key("ModeKey");
                Key("StartKey");
                WaitForCompletion();
                Save(fault ? "fault" : "complete");
                var batch = model.LastBatch ?? throw new Exception(model.Message);
                Console.WriteLine($"{width} x {height} / {model.Message}");
                Key("ReviewKey");
                Check(model.DetailsOpen && model.HasTrace && model.DetailTitle.Contains(model.D.Serial), "review D");
                var scope = console.Find<WaveformView>("Scope");
                Check(scope.EffectiveViewport.X.Maximum >= 25.49, "initial waveform extent");
                Check(scope.GetChannelRange("voltage").Maximum > batch.Traces["D"].Samples.Max(), "peak margin");
                scope.Zoom(2);
                Key("FitKey");
                Check(scope.EffectiveViewport.X.Maximum >= 25.49, "fit waveform");
                Save("wave");
                Key("CKey");
                Check(model.HasTrace != fault, "C waveform");
                if (fault) Check(model.Wave.Series.Count == 0 && model.C.Reading == "—", "no stale C data");
                Key("AKey");
                var trace = batch.Traces["A"];
                Check(model.HasTrace && Math.Abs(Math.Sqrt(trace.Samples.Average(x => x*x)) -
                    batch.Results.Single(r => r.StationId == "A").Outputs["rms"].Number) < 1e-9, "RMS source");
                Key("ReturnKey");
                Check(!model.DetailsOpen, "back");
                Check(batch.Results.Count == 4 && batch.Results.All(r => r.Simulation &&
                    r.CampaignId == batch.Id && r.Purpose == TestRunPurpose.Simulation), "simulation identity");
                Check(batch.Results.Count(r => r.Verdict == TestVerdict.Pass) == (fault ? 2 : 3), "pass count");
                Check(model.D.Status == "超限" && model.D.Reading != "—", "out of limit");
                Check(model.C.Status == (fault ? "异常" : "合格"), "C status");
                Check(batch.Results.Single(r => r.StationId == "D").DutId == model.D.Serial, "frozen serial");
                foreach (var result in batch.Results.Where(r => r.State == TestRunState.Completed))
                    foreach (string file in new[] { "result.json", "measurements.csv", "report.html" })
                        Check(result.EvidenceComplete && File.Exists(Path.Combine(batch.Directory, "reports", result.StationId, file)), file);
            }
            Key("HistoryKey");
            void WaitHistory()
            {
                var clock = Stopwatch.StartNew();
                while (model.HistoryLoading && clock.Elapsed < TimeSpan.FromSeconds(20)) session.Pump(4);
                session.WaitForIdle();
                Check(!model.HistoryLoading && model.HistoryOpen, "history opened");
            }
            WaitHistory();
            var panel = console.Find<ComponentHost>("Archive").MountedComponent!;
            void ArchiveKey(string name)
            {
                var rect = panel.Find<Button>(name).WindowBounds;
                Tap(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                WaitHistory();
            }
            model.Filter = model.D.Serial;
            ArchiveKey("SearchKey");
            Check(model.ArchiveTrace && model.HistoryText.Contains("2.5") && model.HistoryText.Contains("报告已核验"), model.HistoryText);
            string previous = model.HistoryText;
            Save("history");
            ArchiveKey("StatsKey");
            Check(model.HistoryText.Contains("首测通过"), "filtered statistics");
            ArchiveKey("DeliveryKey");
            Check(model.HistoryHeader.StartsWith("本地交付已核验"), model.HistoryHeader);
            ArchiveKey("OlderKey");
            Check(model.HistoryText != previous, "same SN across campaigns");
            ArchiveKey("LogKey");
            Check(model.LogMode && model.HistoryText.Length > 0, "journal");
            var back = panel.Find<Button>("CloseKey").WindowBounds;
            Tap(back.X + 30, back.Y + 20);
            Check(!model.HistoryOpen, "leave history");
            var archive = new RunArchive(root);
            var lastBatch = model.LastBatch!;
            var records = archive.SearchAsync(lastBatch.Id.ToString("N")).GetAwaiter().GetResult().Rows;
            Check(records.Length == 4 && archive.SearchAsync("", DateTimeOffset.UtcNow.AddDays(1)).Result.Rows.Length == 0, "batch and date");
            var delivery = new LocalDelivery(root);
            var aKey = records.Single(row => row.Station == "A").Key;
            var prepared = delivery.PrepareAsync(aKey).GetAwaiter().GetResult();
            string receiver = Path.Combine(lastBatch.Directory, "..", "delivery", aKey.Batch.ToString("N"), aKey.Run.ToString("N"));
            Check(!File.Exists(Path.Combine(receiver, "received.json")), "interruption before receipt");
            var retry = new LocalDelivery(root).DeliverAsync(aKey).GetAwaiter().GetResult();
            Check(prepared == retry && retry == delivery.DeliverAsync(aKey).Result, "reopen idempotent delivery");
            File.AppendAllText(Path.Combine(receiver, "result.json"), "changed");
            try { delivery.Confirm(retry); throw new Exception("accepted changed payload"); }
            catch (InvalidDataException) { }
            var c = archive.ReadAsync(records.Single(row => row.Station == "C").Key).Result;
            Check(c.Trace == null && c.Run.State == TestRunState.Error, "historical disconnect");
            var dKey = records.Single(row => row.Station == "D").Key;
            File.Delete(Path.Combine(lastBatch.Directory, "data", "content", lastBatch.Traces["D"].Source.ToString("N") + ".bin"));
            var damaged = archive.ReadAsync(dKey).Result;
            Check(damaged.Trace == null && damaged.Evidence.Contains("缺失") && damaged.Run.Verdict == TestVerdict.Fail, "missing historic attachment");
            try { delivery.DeliverAsync(dKey).GetAwaiter().GetResult(); throw new Exception("delivered missing evidence"); }
            catch (InvalidDataException) { }
            Key("StartKey");
            Key("StopKey");
            WaitForCompletion();
            Check(!model.CanStop && model.A.Editable && (model.LastBatch is null ||
                model.LastBatch.Results.Any(r => r.State == TestRunState.Cancelled)), "cancel");
            Key("ModeKey");
            Key("EngineeringKey");
            Check(model.EngineeringOpen, "engineering");
            var editor = console.Find<ComponentHost>("Programs").MountedComponent!;
            void InPanel(DslComponent page, string name)
            {
                var rect = page.Find<Button>(name).WindowBounds;
                Tap(rect.X + rect.Width/2, rect.Y + rect.Height/2);
            }
            InPanel(editor, "StudioKey");
            Check(model.StudioOpen && model.ScriptSource.Contains("function* flow"), model.ScriptStatus);
            var studio = console.Find<ComponentHost>("StudioView").MountedComponent!;
            model.ProjectName = "LoadSweep";
            InPanel(studio, "OpenKey");
            InPanel(studio, "DriverKey");
            Check(model.ScriptSource.Contains("function exchange"), "driver tab");
            InPanel(studio, "ItemsKey");
            Check(model.ScriptSource.Contains("function evaluate"), "items tab");
            InPanel(studio, "FlowKey");
            string savedFlow = model.ScriptSource;
            var code = studio.Find<TextBox>("Source");
            Tap(code.WindowBounds.X + 22, code.WindowBounds.Y + 18);
            code.Select(0, code.Text.Length);
            session.CommitText("function* flow() {");
            session.Window.VirtualKeyboard.Hide();
            session.WaitForIdle();
            Check(model.ScriptSource == "function* flow() {", "script editor input");
            InPanel(studio, "CheckKey");
            WaitForCompletion();
            Check(model.ScriptDirty && model.ScriptOutput.Contains("flow.js"), model.ScriptOutput);
            InPanel(studio, "UndoKey");
            Check(model.ScriptSource == savedFlow && !model.ScriptDirty, "revert script");
            InPanel(studio, "CheckKey");
            WaitForCompletion();
            Check(model.ScriptStatus.Contains("通过"), model.ScriptOutput);
            for (int i = 0; i < 3; i++) InPanel(studio, "TargetKey");
            InPanel(studio, "RunKey");
            WaitForCompletion();
            Check(model.ScriptStatus.Contains("Fail") && model.ScriptOutput.Contains("偏差复核"), model.ScriptOutput);
            Save("studio");
            if (width == 1920)
            {
                model.ProjectName = "Visual";
                InPanel(studio, "BlankKey");
                Check(model.ScriptSource == "", model.ScriptStatus);
                InPanel(studio, "TreeKey");
                Check(model.SequenceOpen, model.ScriptStatus);
                var recipe = console.Find<ComponentHost>("RecipeView").MountedComponent!;
                InPanel(recipe, "InstallKey");
                Check(model.SequenceTree.Contains("meter") && model.ScriptDirty, model.ScriptStatus);
                void Append(string arg, string low, string high, string group)
                {
                    model.StepArg = arg;
                    model.StepLow = low;
                    model.StepHigh = high;
                    model.StepGroup = group;
                    InPanel(recipe, "AddKey");
                    Check(model.ScriptStatus.Contains("已写入"), model.ScriptStatus);
                    InPanel(recipe, "LibraryKey");
                }
                Append("1","1","1","setup");
                Append("0","4.95","5.05","main");
                Append("128","0","0.1","main");
                InPanel(recipe, "LibraryKey");
                Append("0","0","0","cleanup");
                InPanel(recipe, "ProductKey");
                Check(model.SequenceTree.Contains("DC12") && model.SequenceTree.Contains("11.9"), model.SequenceTree);
                InPanel(recipe, "ProductKey");
                InPanel(recipe, "ToggleKey");
                Check(model.StepTitle.Contains("禁用"), model.StepTitle);
                InPanel(recipe, "ToggleKey");
                InPanel(recipe, "NextKey");
                InPanel(recipe, "NextKey");
                session.WaitForIdle();
                Save("sequence");
                InPanel(recipe, "CloseKey");
                InPanel(studio, "SaveKey");
                InPanel(studio, "DriverKey");
                model.BreakLine = "5";
                InPanel(studio, "DebugKey");
                void WaitForPause()
                {
                    var timer = Stopwatch.StartNew();
                    while (!model.ScriptPaused && model.Busy && timer.Elapsed.TotalSeconds < 8) session.Pump(5);
                    session.WaitForIdle();
                    Check(model.ScriptPaused && model.ScriptOutput.Contains("amps"), model.ScriptStatus + model.ScriptOutput);
                }
                WaitForPause();
                Save("breakpoint");
                InPanel(studio, "StepKey");
                WaitForPause();
                Check(!model.ScriptStatus.EndsWith(" L5"), model.ScriptStatus);
                InPanel(studio, "GoKey");
                WaitForPause();
                InPanel(studio, "GoKey");
                WaitForCompletion();
                Check(model.ScriptStatus.Contains("Fail") && model.ScriptStatus.Contains("4 步"), model.ScriptStatus + model.ScriptOutput);
                var reopened = new ConsoleViewModel(root, session.Window.Application.Dispatcher);
                reopened.OpenStudio();
                Check(reopened.ProjectName == "Visual" && reopened.BreakLine == "5" &&
                    reopened.ScriptSource.Contains("function load") && reopened.ProjectTree.Contains("cleanup"), "workspace restore");
            }
            if (width == 1920)
            {
                void PublishVisual(int version)
                {
                    InPanel(studio, "PublishKey");
                    WaitForCompletion();
                    Check(model.ScriptStatus.Contains("Visual v" + version), model.ScriptStatus + model.ScriptOutput);
                }
                PublishVisual(1);
                InPanel(studio, "TreeKey");
                var sequence = console.Find<ComponentHost>("RecipeView").MountedComponent!;
                InPanel(sequence, "ProductKey");
                InPanel(sequence, "CloseKey");
                InPanel(studio, "SaveKey");
                PublishVisual(2);
                InPanel(studio, "Versions");
                InPanel(studio, "Restore");
                Check(model.ScriptDirty && model.ProjectTree.Contains("DC5"), model.ScriptStatus);
                InPanel(studio, "SaveKey");
                PublishVisual(3);
                InPanel(studio, "UseKey");
                Check(model.ScriptMode && model.ProgramTitle.Contains("v3"), model.ProgramTitle);
                Key("StartKey");
                WaitForCompletion();
                Check(model.LastBatch?.Traces.Count == 4 && model.LastBatch.Results.All(r =>
                    r.PlanVersion == 3 && r.Steps[1].Outputs["low"].Number == 4.95), model.Message);
                Key("ReviewKey");
                Check(model.HasTrace && model.ItemNames.Contains("纹波"), model.DetailInfo);
                Save("lab");
                Key("ReturnKey");
                Key("LineKey");
                var scriptLinePanel = console.Find<ComponentHost>("Continuous").MountedComponent!;
                void WaitForStation()
                {
                    var timer = Stopwatch.StartNew();
                    while (!model.LineIdle && timer.Elapsed.TotalSeconds < 15) session.Pump(5);
                    session.WaitForIdle();
                    Check(model.LineIdle, model.LineStatus + model.Message);
                }
                WaitForStation();
                foreach (var serial in new[] { "VIS-001", "VIS-002" })
                {
                    model.Scan = serial;
                    InPanel(scriptLinePanel, "AssignKey");
                    InPanel(scriptLinePanel, "RunKey");
                    WaitForStation();
                    Check(model.SlotA.Contains(serial) && model.SlotA.Contains("合格"), model.SlotA + model.LineStatus);
                }
                InPanel(scriptLinePanel, "EndKey");
                WaitForCompletion();
                Key("EngineeringKey");
                InPanel(editor, "StudioKey");
            }
            model.ProjectName = "Bench" + width;
            InPanel(studio, "NewKey");
            model.ScriptSource = "function* flow(){yield test('test','load',1,'identity','A',1,1);}";
            InPanel(studio, "SaveKey");
            Check(!model.ScriptDirty && model.ScriptStatus.Contains("保存"), model.ScriptStatus);
            InPanel(studio, "OpenKey");
            InPanel(studio, "RunKey");
            WaitForCompletion();
            Check(model.ScriptStatus.Contains("Pass") && model.ScriptStatus.Contains("1 步"), model.ScriptOutput);
            InPanel(studio, "PublishKey");
            WaitForCompletion();
            Check(model.ScriptStatus.Contains("已发布"), model.ScriptStatus + model.ScriptOutput);
            var operatorConsole = new ConsoleViewModel(root, session.Window.Application.Dispatcher, engineer: false);
            operatorConsole.UsePublishedProject("Bench" + width);
            Check(operatorConsole.ScriptMode && !operatorConsole.CanEngineer, "operator release");
            model.ScriptSource = "function* flow(){throw new Error('unpublished');}";
            InPanel(studio, "UseKey");
            Check(!model.StudioOpen && !model.EngineeringOpen && model.ScriptMode, "activate published version");
            Key("StartKey");
            WaitForCompletion();
            Check(model.LastBatch?.Results.All(r => r.Purpose == TestRunPurpose.Simulation && r.Simulation &&
                r.Steps.Count == 1 && r.Verdict == TestVerdict.Pass && r.EvidenceComplete) == true, model.Message + model.ItemNote);
            Key("ReviewKey");
            Check(model.ItemNames.Contains("test") && model.A.Reading == "1 / 1", "published script results");
            Key("ReturnKey");
            Key("EngineeringKey");
            InPanel(editor, "StudioKey");
            InPanel(studio, "UndoKey");
            InPanel(studio, "LeaveKey");
            Check(!model.StudioOpen && model.EngineeringOpen, "leave studio");
            InPanel(editor, "PlusKey");
            model.DraftLimit = "0";
            InPanel(editor, "PublishKey");
            Check(model.EngineeringStatus.Contains("0.001"), "limit validation");
            model.DraftLimit = "1.8";
            InPanel(editor, "ActivateKey");
            Check(model.Limit.Contains("3.000"), "ignore unapproved draft");
            Save("program");
            InPanel(editor, "CloseKey");
            Key("StartKey");
            WaitForCompletion();
            var plus = model.LastBatch ?? throw new Exception(model.Message);
            Check(plus.Results.All(r => r.Verdict == TestVerdict.Pass &&
                r.Steps.Any(s => s.Invocation.StepPath.EndsWith("/readback"))), "second model");
            Key("EngineeringKey");
            InPanel(editor, "FlowKey");
            var flow = console.Find<ComponentHost>("FlowEditor").MountedComponent!;
            InPanel(flow, "AddWaitKey");
            InPanel(flow, "AddVoltageKey");
            InPanel(flow, "DeleteKey");
            InPanel(flow, "AddCheckKey");
            InPanel(flow, "UpKey");
            InPanel(flow, "WindowKey");
            InPanel(flow, "WindowKey");
            Save("flow");
            InPanel(flow, "BackKey");
            model.DraftLimit = "1.8";
            InPanel(editor, "PublishKey");
            Check(model.Limit.Contains("1.800"), model.EngineeringStatus);
            InPanel(editor, "CloseKey");
            Key("StartKey");
            WaitForCompletion();
            Check(model.LastBatch?.Results.All(r => r.Verdict == TestVerdict.Fail) == true, "new release " + model.Message);
            var edited = model.LastBatch!.Results[0];
            Check(edited.Steps.Any(step => step.Invocation.StepPath.EndsWith("/item-1") &&
                step.Outputs.ContainsKey("passed")) && edited.Steps.Single(step =>
                step.Invocation.StepPath == "main/statistics").Inputs["start"].Number == 128, "bound steps");
            var old = archive.ReadAsync(new(plus.Id, plus.Results[0].StationRunId)).Result.Run;
            Check(old.Verdict == TestVerdict.Pass && old.Inputs["maximumRms"].Number == 3, "frozen limit");
            Key("EngineeringKey");
            InPanel(editor, "PreviousKey");
            InPanel(editor, "PublishKey");
            Check(model.Limit.Contains("3.000"), "restore as new release");
            if (width == 800)
            {
                InPanel(editor, "DevicesKey");
                var debug = console.Find<ComponentHost>("Diagnostics").MountedComponent!;
                InPanel(debug, "Channel");
                InPanel(debug, "Station");
                InPanel(debug, "Check");
                WaitForCompletion();
                Check(model.DebugResult?.Purpose == TestRunPurpose.Diagnostic && model.DebugLog.Contains("自检通过"), model.DebugLog);
                InPanel(debug, "Capture");
                WaitForCompletion();
                Check(model.DebugResult?.Selection?.DebugPartial == true &&
                    model.DebugResult.State == TestRunState.Completed, model.DebugLog);
                void WaitPause()
                {
                    var clock = Stopwatch.StartNew();
                    while (!model.Paused && model.Busy && clock.Elapsed.TotalSeconds < 8) session.Pump(5);
                    session.WaitForIdle();
                    Check(model.Paused && model.DebugStatus.Contains("statistics"), model.DebugStatus + model.DebugLog);
                }
                InPanel(debug, "Break");
                WaitPause();
                Save("debug");
                InPanel(debug, "Step");
                WaitPause();
                InPanel(debug, "Continue");
                WaitForCompletion();
                Check(model.DebugResult?.Purpose == TestRunPurpose.LiveDebug, "live debug");
                InPanel(debug, "Break");
                WaitPause();
                InPanel(debug, "Cancel");
                WaitForCompletion();
                Check(model.DebugResult?.State == TestRunState.Cancelled, "debug cancel");
                for (int i = 0; i < 4; i++)
                {
                    InPanel(debug, "Fault");
                    InPanel(debug, "Capture");
                    WaitForCompletion();
                    Check(model.DebugResult?.State is TestRunState.Error or TestRunState.TimedOut, model.DebugLog);
                }
                InPanel(debug, "Close");
            }
            InPanel(editor, "LimitsKey");
            var limits = console.Find<ComponentHost>("LimitsEditor").MountedComponent!;
            void TouchLimit(string name)
            {
                var rect = limits.Find<Button>(name).WindowBounds;
                Check(rect.Width >= 44 && rect.Height >= 44 && rect.Bottom <= height && rect.Right <= width, name + " " + rect);
                InPanel(limits, name);
            }
            TouchLimit("AllKey");
            TouchLimit("CancelKey");
            Check(!model.LimitsOpen && !model.Flow.Contains("峰峰值"), "discard limit editor");
            InPanel(editor, "LimitsKey");
            TouchLimit("AllKey");
            TouchLimit("CurrentKey");
            TouchLimit("HighKey");
            TouchLimit("OneKey");
            TouchLimit("SaveKey");
            Check(model.LimitsOpen && model.MetricStatus.Contains("上下限"), "reversed limits");
            TouchLimit("HighKey");
            TouchLimit("TwoKey");
            TouchLimit("SixKey");
            TouchLimit("OhmKeyButton");
            TouchLimit("ZeroKey");
            TouchLimit("SaveKey");
            Check(model.LimitsOpen && model.MetricStatus.Contains("阻值"), "invalid resistance");
            TouchLimit("OhmKeyButton");
            TouchLimit("OneKey");
            TouchLimit("ZeroKey");
            TouchLimit("OneKey");
            Check(model.LimitComparison.Contains("[20, 26] mA") && model.LimitComparison.Contains("101 Ω"), model.LimitComparison);
            Save("limits");
            TouchLimit("SaveKey");
            Check(model.Flow.Contains("101 Ω") && model.Flow.Contains("26] mA"), model.Flow);
            InPanel(editor, "PublishKey");
            Check(model.ProgramTitle.Contains("6 项"), model.EngineeringStatus);
            InPanel(editor, "CloseKey");
            Key("ModeKey");
            Key("ModeKey");
            Check(model.Mode.Contains("开路"), model.Mode);
            Key("StartKey");
            WaitForCompletion();
            Check(model.C.Status == "超限" && model.A.Status == "合格", model.Message);
            if (width == 1920)
            {
                Check(model.Wide && console.Find<WaveformView>("Preview").WindowBounds.Width > 450, "1080p preview");
                Key("PreviewA");
                Check(model.DetailTitle.Contains(model.A.Serial) && !model.DetailsOpen, "inline A");
                Key("PreviewC");
                Save("multi");
            }
            Key("ReviewKey");
            Check(model.ShowItems && model.DetailTitle.Contains(model.C.Serial) &&
                model.FailedItems.StartsWith("超限") && model.ItemNames.Contains("负载电流") &&
                model.ItemNote.Contains("开路") && model.ItemNote.Contains("101 Ω"), model.ItemNote);
            Save("verdicts");
            if (!model.Wide) Key("ItemsKey");
            Check(model.HasTrace && (model.Wide || !model.ShowItems), "waveform after multi-item review");
            Key("ReturnKey");
            Key("HistoryKey");
            WaitHistory();
            model.Filter = model.C.Serial;
            ArchiveKey("SearchKey");
            Check(model.HistoryText.Contains("负载电流") && model.HistoryText.Contains("开路"), model.HistoryText);
            InPanel(panel, "CloseKey");
            Key("ModeKey");
            Check(model.Mode.Contains("减半"), model.Mode);
            Key("ModeKey");
            Key("EngineeringKey");
            InPanel(editor, "PreviousKey");
            InPanel(editor, "PublishKey");
            Check(!model.ProgramTitle.Contains("6 项"), "restore without range checks");
            InPanel(editor, "StdKey");
            InPanel(editor, "ActivateKey");
            InPanel(editor, "CloseKey");
            if (width == 800)
            {
                var restricted = new ConsoleViewModel(root, session.Window.Application.Dispatcher, engineer: false);
                restricted.OpenStudio();
                Check(!restricted.CanEngineer && !restricted.StudioOpen, "operator capability");
                Key("LineKey");
                var line = console.Find<ComponentHost>("Continuous").MountedComponent!;
                void LineWait()
                {
                    var clock = Stopwatch.StartNew();
                    while (!model.LineIdle && clock.Elapsed.TotalSeconds < 20) session.Pump(4);
                    session.WaitForIdle();
                    Check(model.LineIdle, model.LineStatus + model.Message);
                }
                void Load(string station, string serial)
                {
                    InPanel(line, "Slot" + station + "Key");
                    model.Scan = serial;
                    InPanel(line, "AssignKey");
                }
                LineWait();
                InPanel(line, "PairKey");
                Check(model.LineStatus.Contains("序列号"), model.LineStatus);
                var scanner = line.Find<TextBox>("Scanner").WindowBounds;
                Tap(scanner.X + 20, scanner.Y + 20);
                session.CommitText("L-001");
                session.PressKey(SimpleSharp.Gui.Key.Enter);
                Check(model.SlotA.Contains("L-001") && model.LineStatus.StartsWith("已装载"), "scanner Enter " + model.LineStatus);
                Save("scan");
                InPanel(line, "RunKey");
                Load("B", "L-002");
                InPanel(line, "RunKey");
                LineWait();
                Check(model.SlotA.Contains("合格") && model.SlotB.Contains("合格"), model.SlotA + model.SlotB + model.LineStatus);
                InPanel(line, "RunKey");
                Check(model.LineStatus.Contains("已接纳。"), "duplicate admission");
                InPanel(line, "RetestKey");
                LineWait();
                Load("A", "L-003");
                InPanel(line, "RunKey");
                LineWait();
                Load("C", "L-004");
                Load("D", "L-005");
                InPanel(line, "PairKey");
                LineWait();
                Save("line");
                Check(model.SlotC.Contains("合格") && model.SlotD.Contains("超限"), model.LineStatus + model.SlotC + model.SlotD);
                InPanel(line, "EndKey");
                WaitForCompletion();
                var repeated = archive.SearchAsync("L-002").Result.Rows;
                Check(repeated.Length == 2 && repeated[0].RetestGroup != null &&
                    repeated[0].RetestGroup == repeated[1].RetestGroup, "explicit group");
                var totals = QualitySummary.From(archive.SearchAsync("L-00").Result.Rows);
                Check(totals.Total == 6 && totals.First == 5 && totals.FirstPassed == 4 && totals.Failed == 1, totals.ToString());
                var pair = archive.SearchAsync("L-00").Result.Rows.Where(r => r.Station is "C" or "D").ToArray();
                Check(pair.Length == 2 && pair.Select(r => archive.ReadAsync(r.Key).Result.Run.CampaignId)
                    .Distinct().Single() is not null, "shared coordinated identity");
            }
            console.Dispose();
            if (width == 1280)
            {
                var state = new ProgramCatalog(root);
                var initial = state.Read();
                state.Save(initial, "STD");
                try { state.Save(initial, "PLUS"); throw new Exception("stale publish accepted"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("版本已变化")) { }
                File.WriteAllText(Path.Combine(root, "programs.json"), "{");
                var readOnly = new ConsoleViewModel(root, session.Window.Application.Dispatcher);
                Check(!readOnly.CanOperate && !readOnly.CanEngineer && readOnly.AtHome, "catalog fallback");
            }
        }
        if (args.FirstOrDefault(a => a.StartsWith("--cycles=")) is { } option)
            Endurance.RunAsync(root, int.Parse(option[9..]), args.Contains("--full")).GetAwaiter().GetResult();
        return 0;
    }
    finally
    {
        if (args is ["--gui-music" or "--gui-music-pick" or "--gui-music-tree" or "--plan-editor", ..] && OperatingSystem.IsWindows()) GuiHostChecks.RemoveMusicRunDirectory(root);
        else if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
});

static void Check(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}
