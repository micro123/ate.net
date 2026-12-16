using Ate;
using SimpleSharp.TestEngine;

internal static class ReportDeliveryChecks
{
    private sealed class Probe : ITestStep
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Executions;

        public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
        {
            if (Interlocked.Increment(ref Executions) == 1)
            {
                Started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            return new(new Dictionary<string, TestValue>(), TestVerdict.Pass);
        }
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Simulation report delivery: " + reason);
    }

    internal static async Task Run(string root)
    {
        var storage = Path.Combine(root, "required-reports");
        var batch = Guid.NewGuid();
        string folder = Path.Combine(storage, batch.ToString("N"));
        string reports = Path.Combine(folder, "reports");
        var probe = new Probe();
        var registry = new TestRegistry();
        registry.Register(new TestStepRegistration("probe", 1, [], [], () => probe));
        var plan = registry.Compile(new()
        {
            Id = "delivery", Version = 1, Title = "仿真报告",
            Main = new() { Id = "probe", TypeId = "probe" }
        });
        var template = new TestReportDefinition("delivery", 1, "仿真报告");
        TestRunOptions Options(string directory) => new(CampaignId: batch, Purpose: TestRunPurpose.Simulation,
            Report: template, ReportDirectory: directory, ReportRequired: true);
        string cancel = Path.Combine(reports, "cancel");
        string queued = Path.Combine(reports, "queued");
        string complete = Path.Combine(reports, "complete");
        RunKey cancelled, finished;
        await using (var data = new TestDataStore(Path.Combine(folder, "data")))
        await using (var host = new TestEngineHost(registry, data))
        {
            host.ConfigureStation(new("A", []));
            var service = new TestReportService(data);
            var first = host.Submit("A", "WAIT", plan, options: Options(cancel));
            await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var waiting = host.Submit("A", "NOT-STARTED", plan, options: Options(queued));
            waiting.Cancel();
            var stopped = await waiting.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check(stopped.State == TestRunState.Cancelled && stopped.Steps.Count == 0 &&
                service.Jobs(waiting.Id).Count == 0, "expected a ticket cancelled in the queue");

            // Temporarily make the output parent unavailable. The engine must keep both fixed measurements.
            File.WriteAllText(reports, "busy");
            first.Cancel();
            var original = await first.Completion;
            var second = host.Submit("A", "DONE", plan, options: Options(complete));
            var passed = await second.Completion;
            Check(original.State == TestRunState.Cancelled && !original.EvidenceComplete &&
                passed.State == TestRunState.Completed && !passed.EvidenceComplete, "failed delivery state");
            foreach (var ticket in new[] { first, second })
                Check(service.Jobs(ticket.Id) is [{ State: "Failed" }] &&
                    data.Manifest(ticket.Id).Artifacts.Count == 4, "expected failed job with result and receipt");
            File.Delete(reports);
            var archived = await RunData.FinishReportAsync(data, original, cancel);
            var recovered = await RunData.FinishReportAsync(data, passed, complete);
            var skipped = await RunData.FinishReportAsync(data, stopped, queued);
            Check(archived.State == original.State && archived.Verdict == original.Verdict && !archived.EvidenceComplete &&
                archived.Steps.Single().Invocation == original.Steps.Single().Invocation, "changed cancelled result");
            Check(recovered.EvidenceComplete && recovered.Verdict == passed.Verdict && recovered.Errors.Count == 0 &&
                recovered.Steps.Single().Invocation == passed.Steps.Single().Invocation, "completed result not restored");
            Check(!skipped.EvidenceComplete && skipped.State == TestRunState.Cancelled && skipped.Steps.Count == 0,
                "queue cancellation changed");
            foreach (var ticket in new[] { first, second, waiting })
            {
                var jobs = service.Jobs(ticket.Id);
                Check(jobs.Count == (ticket == waiting ? 1 : 2) && jobs.Count(TestReports.VerifyDelivery) == 1 &&
                    data.Manifest(ticket.Id).Artifacts.Count(f => f.Descriptor.Name == "result") == 1, "receipt or measurement count");
            }
            Check(probe.Executions == 2, "replayed a measurement");
            cancelled = new(batch, first.Id);
            finished = new(batch, second.Id);

            // Never overwrite another file or recreate a report which has already been delivered.
            string occupied = Path.Combine(reports, "occupied");
            File.WriteAllText(occupied, "mine");
            var conflict = await host.Submit("A", "CONFLICT", plan, options: Options(occupied)).Completion;
            var unchanged = await RunData.FinishReportAsync(data, conflict, occupied);
            Check(!unchanged.EvidenceComplete && File.ReadAllText(occupied) == "mine" &&
                service.Jobs(conflict.StationRunId) is [{ State: "Failed" }], "overwrote an existing target");
            string blocked = Path.Combine(occupied, "report");
            var pending = await host.Submit("A", "BLOCKED", plan, options: Options(blocked)).Completion;
            var failed = await RunData.FinishReportAsync(data, pending, blocked);
            Check(!failed.EvidenceComplete && failed.Errors.Count > 0 &&
                service.Jobs(pending.StationRunId).Count(j => j.State == "Failed") == 2, "unbounded or silent failure");
            await RunData.FinishReportAsync(data, archived, cancel);
            Check(service.Jobs(first.Id).Count == 2 && probe.Executions == 4, "duplicate delivery");
        }

        var archive = new RunArchive(storage);
        string html = Path.Combine(cancel, "report.html");
        Task<ArchivedRun> opening;
        using (var busy = File.Open(html, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            opening = archive.ReadAsync(cancelled);
            Check(!opening.IsCompleted, "did not retry a temporarily unreadable report");
        }
        var reopened = await opening;
        Check(reopened.ReportVerified && !reopened.IntegrityVerified && reopened.Traces.Length == 0 &&
            reopened.Run.State == TestRunState.Cancelled, "cancelled report did not survive a temporary read lock");
        var good = await archive.ReadAsync(finished);
        Check(good.ReportVerified && good.IntegrityVerified, "reopen completed");
        File.AppendAllText(Path.Combine(complete, "report.html"), "changed");
        var changed = await archive.ReadAsync(finished);
        Check(!changed.ReportVerified && !changed.IntegrityVerified, "accepted altered delivery");
        File.Delete(Path.Combine(complete, "result.json"));
        var missing = await archive.ReadAsync(finished);
        Check(!missing.ReportVerified && !missing.IntegrityVerified &&
            !File.Exists(Path.Combine(complete, "result.json")), "archive reader wrote missing report");
        Console.WriteLine("Verified bounded report recovery after queue cancellation, blocked output and temporary read lock. No replay or overwrite.");
    }
}
