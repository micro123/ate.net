using SimpleSharp.TestEngine;

namespace Ate;

// A batch already accepted by Runner owns one durable run per station, even
// when cancellation arrives between saving the snapshot and submitting the
// last station. The engine holds admission until identity registration completes.
public sealed class StationSubmission
{
    private int _submitted;

    /// <summary>Submits one already admitted station and persists its run identity before releasing the first step.</summary>
    public Task<TestRunResult> RunAsync(TestEngineHost host, string stationId, string serial, CompiledTestPlan plan,
        TestRunOptions options, Action<Guid> persistRunId, Action<TestRun>? publish, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(persistRunId);
        return RunCore(host, new(stationId, serial), plan, options, cancellationToken, persistRunId, publish);
    }

    internal Task<TestRunResult> Run(TestEngineHost host, StationInput input, CompiledTestPlan plan,
        TestRunOptions options, CancellationToken token, Action<string, Guid>? submitted) =>
        RunCore(host, input, plan, options, token, id => submitted?.Invoke(input.Id, id), null);

    private async Task<TestRunResult> RunCore(TestEngineHost host, StationInput input, CompiledTestPlan plan,
        TestRunOptions options, CancellationToken token, Action<Guid> persistRunId, Action<TestRun>? publish)
    {
        if (Interlocked.Exchange(ref _submitted, 1) != 0) throw new InvalidOperationException("This station was already submitted.");
        var ticket = await host.SubmitRegisteredAsync(input.Id, input.Serial, plan, run =>
        {
            // Persist and publish the run identity before the first event. In
            // particular, a late "running" must never replace an entry pause.
            persistRunId(run.Id);
            if (!token.IsCancellationRequested) publish?.Invoke(run);
            // CancelAsync marks the batch before it dispatches the registered
            // callbacks. Keep the admission gate closed in that interval.
            if (token.IsCancellationRequested) run.Cancel();
            return ValueTask.CompletedTask;
        }, cancellationToken: token, options: options).ConfigureAwait(false);
        return await ticket.Completion.ConfigureAwait(false);
    }
}
