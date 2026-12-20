using Ate;
using Ate.Controls;
using Ate.Outputs;
using Ate.Runner;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;

internal static partial class StationChecks
{
    // Handoff is intentionally interrupted after capture. On restart there is
    // neither an authoring project nor an executable package beside the host.
    internal static void CheckHandoff(string root)
    {
        var project = Project() with
        {
            Operator = OperatorPlan.Default with { Review = true },
            Dashboard = [new Tile("序列号 当前工位", 0, 0, 12, DashboardLayout.Rows, "本件")]
        };
        project = project.WithDisplay(ViewExamples.Stations(project, "voltage"));
        var file = RunPackage.Publish(root, project);
        var profile = Profile() with { Mode = StationMode.Independent };
        string history = Path.Combine(root, "restore-station");
        var release = RunPackage.Open(file, out var bytes).WithStations(profile);
        string target = release.Stations.ScanOrder[^1];
        string other = release.Stations.ScanOrder[0];
        string serial = "REVIEW-" + target;
        using (var first = new RunnerInstance(history))
        {
            var ledger = new RunnerLedger(first);
            ledger.Execute(Guid.NewGuid(), release, bytes, [new(target, serial)], [], default).GetAwaiter().GetResult();
            Check(ledger.HasPending, "no pending ticket");
        }

        File.Delete(file);
        using var instance = new RunnerInstance(history);
        RunnerHost host = null!;
        RunnerModel model = null!;
        RunnerWindow view = null!;
        using var ui = TestSession.Start("Receipt", () =>
        {
            var dispatcher = Application.Current!.Dispatcher;
            host = new(instance, a => dispatcher.TryPost(a), null, "desktop");
            model = new(host.Bench);
            view = new(model);
            return view.Root;
        }, 800, 480, backend: BackendKind.Offscreen, initialize: app => app.Theme = RunnerTheme.Value);
        using var lifetime = host;
        using var controls = view;
        using var bindings = new RunnerBindings(ui.Window, view, host);
        ui.WaitForIdle();
        var grid = view.Find<DataGrid<int>>("ReviewGrid");
        Check(model.Bench.Recovering && !model.CanChange && !model.Running && model.ReceiptPending &&
            model.Selected == target && bindings.VisibleLines is [{ Status: "合格" } line] &&
            line.Station == target && line.Serial == serial && grid.IsEffectivelyVisible &&
            grid.WindowBounds.Height >= grid.HeaderHeight + grid.ItemHeight,
            $"pending review {target}: {model.Selected} {model.Status} {grid.WindowBounds}");
        string directory = model.LastDirectory!;
        Click(ui, view.Find<Button>("MonitorKey"));
        Check(model.Monitoring && model.Readings.Keys.SequenceEqual([target]) &&
            model.Readings[target].Any(s => s.Node == "voltage" && s.Count == 1) &&
            model.Readings[target].Any(s => s.Node == "wave" && s.Count > 1) &&
            view.Find<MonitorView>("Monitor").Selected != null &&
            view.Find<TextBlock>("MonitorTitle").Text.Contains(serial), "restored monitor must include the original readings and waveform");
        Click(ui, view.Find<Button>("MonitorKey"));
        Click(ui, view.Find<Button>("PageKey"));
        var deck = view.Find<ViewDeck>("Deck");
        Until(ui, () => deck.Canvas?.Source("stationA_v1") != null && !deck.Canvas.Loading, () => deck.Conclusion);
        Check(model.Viewing && model.CompletedOutputs?.Batch == model.Active!.BatchId &&
            deck.Canvas!.Source("stationA_v1")!.Identity.Station == target, "restored page must belong to the pending station");
        Click(ui, view.Find<Button>("PageKey"));
        Click(ui, bindings.Cards[other].Pick);
        Check(!model.Finished && !grid.IsEffectivelyVisible && bindings.VisibleLines.Count == 0 &&
            model.Readings.Count == 0 && model.CompletedOutputs == null &&
            !bindings.Input(other).IsEffectivelyEnabled && !model.CanChange &&
            !view.Find<Button>("StartKey").IsEffectivelyEnabled, "recovery unlocked a different job");
        Click(ui, bindings.Cards[target].Pick);
        Check(model.ReceiptPending && model.Selected == target && grid.IsEffectivelyVisible &&
            bindings.VisibleLines.Single().Serial == serial, "lost restored station");
        Click(ui, view.Find<Button>("ReceiptKey"));
        Check(!model.ReceiptPending && model.Finished && File.Exists(Path.Combine(directory, "review.json")),
            "missing restored receipt");
        Click(ui, view.Find<Button>("NextKey"));
        Check(!host.Ledger.HasPending && !model.Loaded && !model.Bench.Recovering &&
            !grid.IsEffectivelyVisible && bindings.VisibleLines.Count == 0 && bindings.Cards.Count == 0 &&
            view.Find<Border>("Welcome").IsEffectivelyVisible, "review-only package remained active");
        Console.WriteLine("Offscreen restart selected the last pending station. Review, receipt and handoff verified at 800x480.");
    }
}
