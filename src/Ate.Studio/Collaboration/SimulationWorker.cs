using System.Diagnostics;
using SimpleSharp.Core.Processes;
using System.Text.Json;
using Ate.Scripts;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Collaboration;

internal static class SimulationWorker
{
    // Only the built-in arithmetic/sweep bench. Never materialize device, GUI,
    // script, replay or extension dependencies from a collaboration request.
    internal static bool Allowed(VisualProject p) =>
        p.Schema == 1 && p.Devices.Length == 0 && p.DeviceRoles == null && p.Tables == null &&
        p.Pcs == null && p.Inspections == null && p.Libraries == null && p.Template == null &&
        p.Display == null && p.Blocks.Length <= 128 &&
        p.Blocks.All(b => b.Component == null && b.Panel == null && b.Action == null &&
            b.Device == "" && b.Code == "" && b.Settings == null && b.Sampling == null &&
            b.Unit.Length <= 32 && FlowEdits.Kinds.Contains(b.Kind));

    internal static async Task<int> Serve()
    {
        using var stop = new CancellationTokenSource();
        try
        {
            var input = Console.OpenStandardInput();
            var snapshot = await StudioLink.Receive<SimulationInput>(input,default);
            // An owner that stopped while sending the snapshot closes the pipe
            // instead of releasing this start barrier.
            if (input.ReadByte() != 1) return 5;
            // This worker is a one-shot process. The owner keeps stdin open until
            // exit and closes it on cancellation. Give the engine a chance to retire.
            new Thread(() =>
            {
                try { input.ReadByte(); }
                catch (IOException) { }
                try { stop.Cancel(); } catch (ObjectDisposedException) { }
            }) { IsBackground=true }.Start();
            if (snapshot.Driver is { } driver)
            {
                SimulationRuntime.Install();
                if (!snapshot.ApprovedProbe()) return 3;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(25));
                var report = await new DriverProbe(driver).RunAsync(Environment.CurrentDirectory,false,deadline.Token);
                if (stop.IsCancellationRequested && !report.Enabled && !report.Isolated) return 5;
                if (report.Enabled || report.Result == null) return 3;
                if (report.Passed && !report.Isolated) return 0;
                if (driver.Link is { Fault:"late",TimeoutMs:<500 } && report.Result.State is TestRunState.Error or TestRunState.TimedOut)
                    return 4;
                return 3;
            }
            var project = snapshot.Project!;
            if (!Allowed(project) || !StationPlan.For(project).Ids.Contains(snapshot.Station)) return 3;
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timer.CancelAfter(TimeSpan.FromSeconds(30));
            var result = await VisualRun.Execute(Environment.CurrentDirectory,project,
                [new(snapshot.Station,"LOCAL-SIM")], timer.Token);
            var run = result.Results.Single();
            if (stop.IsCancellationRequested) return 5;
            if (snapshot.Evidence)
                await TrialEvidence.From(project,result,run).Write(Console.OpenStandardOutput(),timer.Token);
            if (run.State != TestRunState.Completed || !run.Simulation || !run.EvidenceComplete ||
                run.Purpose != TestRunPurpose.LiveDebug) return 3;
            return run.Verdict switch { TestVerdict.Pass => 0, TestVerdict.Fail => 1, _ => 3 };
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 5; }
        catch { return 3; }
    }

    internal sealed record Approval(string Revision, string Digest, string Method, double Value, string Fault, int Timeout)
    {
        internal static Approval Freeze(string revision, DriverDraft draft) =>
            new(revision,PluginPackage.Hash(new { revision, draft }),draft.Method,draft.Input,draft.Link.Fault,draft.Link.TimeoutMs);
    }

    internal sealed record SimulationInput(VisualProject? Project,string Station,DriverDraft? Driver,bool Evidence,Approval? Grant = null)
    {
        internal bool ApprovedProbe()
        {
            try
            {
                if (Project != null || Evidence || Driver == null || Grant == null || !Guid.TryParseExact(Grant.Revision,"N",out _) ||
                    Driver.Link is not { Transport:"uart",Terminator:"lf",Fault:"none" or "late",TimeoutMs:>=100 and <=2000 } ||
                    Driver.Settings != null || (Driver.Definition == null && Driver.Domain != SimulationRuntime.Meter) ||
                    Approval.Freeze(Grant.Revision,Driver) != Grant) return false;
                Driver.Check();
                return true;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }
    }
    internal sealed record Outcome(string State,TrialEvidence? Details = null);

    internal static async Task<Outcome> Run(SimulationInput snapshot,CancellationToken token)
    {
        if (snapshot.Driver == null ? snapshot.Project == null || !Allowed(snapshot.Project) : !snapshot.ApprovedProbe())
            return new("UNSUPPORTED_RUN");
        string root = Path.Combine(Path.GetTempPath(),"Ate.Studio.Simulations");
        string directory = Path.Combine(root,Guid.NewGuid().ToString("N"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(40));
        string result = "OUTCOME_UNKNOWN";
        TrialEvidence? evidence = null;
        bool exited = true;
        try
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(root);
            using var slot = new FileStream(Path.Combine(root,"worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            if (Directory.EnumerateDirectories(root).Any()) return new("CLEANUP_REQUIRED");
            Directory.CreateDirectory(directory);
            var start = new ProcessStartInfo(ScriptWorker.Executable())
            {
                ArgumentList = { "--studio-simulation" }, WorkingDirectory = directory
            };
            start.Environment.Clear();
            foreach (var key in new[] { "SystemRoot","TEMP","TMP","DOTNET_ROOT","HOME","LOCALAPPDATA" })
                if (Environment.GetEnvironmentVariable(key) is string value) start.Environment[key] = value;
            token.ThrowIfCancellationRequested();
            await using var process = InteractiveProcess.Start(start, maximumErrorChars: 0, cancellationToken: token);
            exited = false;
            try
            {
                using var reads = new CancellationTokenSource(TimeSpan.FromSeconds(48));
                var errors = process.StandardError;
                var output = process.StandardOutput.BaseStream;
                var details = snapshot.Evidence ? TrialEvidence.Read(output,reads.Token) : null;
                var drain = details ?? (Task)output.CopyToAsync(Stream.Null,reads.Token);
                // Observe the pipe completions even on early cancellation or a forced stop.
                var streams = Task.WhenAll(drain,errors);
                _ = streams.ContinueWith(t => _ = t.Exception,TaskContinuationOptions.OnlyOnFaulted);
                // Never truncate the input frame on a concurrent stop. EOF after a
                // complete frame is the worker's cancellation signal.
                using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await StudioLink.Send(process.StandardInput.BaseStream,snapshot,startup.Token);
                limit.Token.ThrowIfCancellationRequested();
                process.StandardInput.BaseStream.WriteByte(1);
                await process.StandardInput.BaseStream.FlushAsync(startup.Token);
                int exit = await process.WaitForExitAsync(limit.Token);
                await streams.WaitAsync(limit.Token);
                if (details != null) evidence = await details;
                result = exit switch { 0 => "PASS", 1 => "FAIL", 4 => "SIMULATED_FAULT", _ => "EVIDENCE_INCOMPLETE" };
            }
            catch (OperationCanceledException)
            {
                var stopped = await process.StopAsync(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
                result = !stopped.KillRequested && stopped.ExitCode == 5
                    ? token.IsCancellationRequested ? "CANCELLED" : "TIMEOUT" : "OUTCOME_UNKNOWN";
            }
            finally
            {
                var stopped = await process.StopAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5));
                exited = stopped.Exited;
            }
        }
        catch (OperationCanceledException) { result = token.IsCancellationRequested ? "CANCELLED" : "TIMEOUT"; }
        catch (Exception) { result = "OUTCOME_UNKNOWN"; }
        finally
        {
            try
            {
                if (!exited) result = "CLEANUP_REQUIRED";
                else if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            catch { result = "CLEANUP_REQUIRED"; }
        }
        return new(result,result is "PASS" or "FAIL" or "EVIDENCE_INCOMPLETE" ? evidence : null);
    }
}
