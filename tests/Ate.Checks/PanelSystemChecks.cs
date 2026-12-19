using System.Diagnostics;
using Ate;
using Ate.GuiAutomation.Runtime;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class PanelChecks
{
    internal static async Task SystemRun(string root, string folder, string output, bool preview)
    {
        var install = Fixture(folder);
        var project = ModuleExample.Panel();
        async Task<(BatchResult Batch, TestRunResult Run)> Run(VisualProject source,
            Action<NodeEvent, Process, CancellationTokenSource>? intercept = null)
        {
            using var stop = new CancellationTokenSource(45000);
            var session = new PanelSession(install);
            Guid registered = Guid.Empty;
            Process? child = null;
            try
            {
                var batch = await VisualRun.Execute(root, source, [new("A", "GUI-CHECK")], stop.Token, registered:(station, id) =>
                {
                    Check(station == "A" && session.ProcessId == 0, "panel already running when the ticket was registered");
                    registered = id;
                }, observe:(update, _) =>
                {
                    Check(update.Run != Guid.Empty && registered == update.Run, "run registration missing");
                    if (update.Before && update.Block.Id == "launch") Check(session.ProcessId == 0, "launch before first step");
                    if (session.ProcessId != 0)
                    {
                        child ??= Process.GetProcessById(session.ProcessId);
                        intercept?.Invoke(update, child, stop);
                    }
                    return Task.CompletedTask;
                }, preparedPanel:session);
                var run = batch.Results.Single();
                Check(run.StationRunId == registered && child is { HasExited: true } && session.ProcessId == 0,
                    "child exit or run association");
                return (batch, run);
            }
            finally { child?.Dispose(); }
        }

        static IReadOnlyDictionary<string,TestValue> Fields(TestRunResult run, string node) =>
            run.Steps.Single(s => s.Outputs.GetValueOrDefault("node")?.Text == node).Outputs;
        static bool Retired(TestRunResult run) =>
            run.Callbacks is { Count: 3 } && run.Callbacks.All(c => c.Returned && c.Safety == TestCallbackSafety.SafeRetired) &&
            run.Operations!.TakeLast(4).Select(o => o.Operation).SequenceEqual(["disableInput", "readLoad", "disableOutput", "readback"]);

        var (batch, pass) = await Run(project);
        Check(pass is { State:TestRunState.Completed, Verdict:TestVerdict.Pass, EvidenceComplete:true } && !batch.TemplateFailed,
            $"positive joint run {pass.State} {pass.Verdict} template error {batch.TemplateFailed} " +
            string.Join(" ", pass.Steps.SelectMany(s => s.Diagnostics)));
        Check(Retired(pass), "cleanup and independent readback " + string.Join(",",pass.Operations!.Select(o => o.Operation)));
        Check(Fields(pass, "enter")["panelInput"].Number == 5 && Fields(pass, "shown")["value"].Number == 5.012 &&
            Math.Abs(Fields(pass, "measured")["value"].Number - 4.975) < 1e-10 &&
            Math.Abs(Fields(pass, "compare")["value"].Number - .037) < 1e-10 &&
            Fields(pass, "shownI")["value"].Number == .5 && Fields(pass, "compareI")["value"].Number == 0,
            "actual display and meter readings");
        Check(pass.Steps.Where(s => s.Outputs.ContainsKey("panelAction")).All(s =>
            s.Outputs["panelDigest"].Text == install.Digest && s.Invocation.StationRunId == pass.StationRunId), "one frozen target");
        var key = new RunKey(batch.Id, pass.StationRunId);
        var archive = new RunArchive(root);
        var saved = await archive.ReadAsync(key);
        Check(saved is { IntegrityVerified:true, ReportVerified:true, PanelImages: [{ Control:"display" }] }, saved.Evidence);
        _ = Ate.Outputs.VisualOutputs.History(saved);
        Check(pass.Inputs["panelDigest"].Text == install.Digest, "installation must be frozen in the engine plan");
        await using (var store = new TestDataStore(Path.Combine(batch.Directory, "data")))
        {
            TestRunResult Alter(string node, string field, TestValue value) => pass with
            {
                Steps = pass.Steps.Select(s => s.Outputs.GetValueOrDefault("node")?.Text == node
                    ? s with { Outputs = new Dictionary<string,TestValue>(s.Outputs) { [field] = value } } : s).ToArray()
            };
            var inputs = new Dictionary<string,TestValue>(pass.Inputs) { ["panelDigest"] = TestValue.String(new string('F', 64)) };
            Reject(() => PanelImage.Read(store, pass with { Inputs = inputs }, project));
            Reject(() => PanelImage.Read(store, Alter("enter", "panelInput", TestValue.Numeric(4.8)), project));
            Reject(() => PanelImage.Read(store, Alter("target", "value", TestValue.Numeric(4.8)), project));
            Reject(() => PanelImage.Read(store, Alter("target", "node", TestValue.String("unrelated")), project));
            Reject(() => PanelImage.Read(store, pass, Change(project, "target", b => b with { Value = 4.8 })));
        }
        var image = saved.PanelImages[0];
        var bytes = image.Png;
        if (preview) File.WriteAllBytes(Path.Combine(output, "dc-panel-display.png"), bytes);
        var html = File.ReadAllText(Path.Combine(batch.Directory, "reports", "A", "summary.html"));
        Check(html.Contains("data:image/png;base64," + Convert.ToBase64String(bytes)) && html.Contains("4.975") &&
            html.Contains("5.012") && html.Contains("0.037"), "display snapshot and raw readings on one report");
        var content = Path.Combine(batch.Directory, "data", "content", image.Artifact.ToString("N") + ".bin");
        bytes[^1] ^= 1;
        File.WriteAllBytes(content, bytes);
        Check(await archive.ReadAsync(key) is { IntegrityVerified:false, PanelImages.Length:0 }, "modified image accepted");
        File.Delete(content);
        Check(await archive.ReadAsync(key) is { IntegrityVerified:false, PanelImages.Length:0 }, "missing image accepted");
        Console.WriteLine("Verified a single test ticket, 5.012 V vs 4.975 V, 0.500 A, registered cleanup and screenshot integrity.");

        var narrow = await Run(project with { Specs = project.Specs.Select(s => s.Name == "电压显示误差"
            ? s with { Low = -.02, High = .02 } : s).ToArray() });
        Check(narrow.Run is { State:TestRunState.Completed, Verdict:TestVerdict.Fail, EvidenceComplete:true } &&
            !narrow.Batch.TemplateFailed && Retired(narrow.Run) && Fields(narrow.Run, "snapshot").ContainsKey("screenshot"),
            "out-of-tolerance joint measurement retained its evidence");
        var mismatch = await Run(Change(project, "enter", b => b with { Input = "", Value = 4.95 }));
        Check(mismatch.Run.Verdict == TestVerdict.Pass && Fields(mismatch.Run, "shown")["value"].Number == 4.962 &&
            Math.Abs(Fields(mismatch.Run, "compare")["value"].Number + .013) < 1e-10,
            "recomputed independent display from different input");
        var loadMismatch = await Run(Change(project, "setLoad", b => b with { Value = .6 }));
        Check(loadMismatch.Run.Verdict == TestVerdict.Fail &&
            Math.Abs(Fields(loadMismatch.Run, "compareI")["value"].Number + .1) < 1e-10, "load differs from display");

        var timeout = await Run(Change(project, "locate", b => b with
            { Panel = b.Panel! with { Control = "ready", Type = "TextBlock", TimeoutMs = 150 } }));
        Check(timeout.Run.State == TestRunState.Error && timeout.Run.Steps.Any(s => s.Diagnostics.Any(d => d.Contains("超时"))) &&
            !timeout.Run.Steps.Any(s => s.Outputs.ContainsKey("panelInput")), "timeout never advanced to input");
        var cancel = await Run(project, (update, _, stop) => { if (update.Block.Id == "shown" && update.Before) stop.Cancel(); });
        Check(cancel.Run.State == TestRunState.Cancelled && Retired(cancel.Run),
            $"cancel and retire both device roles and the panel: {cancel.Run.State} " +
            string.Join(",", cancel.Run.Callbacks!.Select(c => c.Safety + "/" + c.ErrorCode)) + " " +
            string.Join(",", cancel.Run.Operations!.Select(o => o.Operation)));
        var disconnect = await Run(project, (update, child, _) =>
        {
            if (update.Block.Id != "shown" || !update.Before) return;
            child.Kill();
            Check(child.WaitForExit(3000), "fixture did not exit");
        });
        Check(disconnect.Run.State == TestRunState.Error && disconnect.Run.Verdict != TestVerdict.Pass &&
            disconnect.Run.Callbacks!.Any(c => c.ErrorCode == "PanelExitUnconfirmed") &&
            disconnect.Run.Callbacks!.Count(c => c.Returned && c.Safety == TestCallbackSafety.SafeRetired) == 2,
            "lost GUI remains unconfirmed and both instruments retire");
        Console.WriteLine("Tolerance, independent input and load edits, timeout, cancellation and unexpected target loss passed.");
    }
}
