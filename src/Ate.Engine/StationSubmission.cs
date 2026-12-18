using SimpleSharp.TestEngine;

namespace Ate;

// A batch already accepted by Runner owns one durable run per station, even
// when cancellation arrives between saving the snapshot and submitting the
// last station. Do not pass a pre-cancelled token to Submit, which would
// refuse to create the ticket. Hold the first operation until Cancel is wired.
public sealed class StationSubmission
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The first step must await this gate before any target connection or input.
    public Task BeforeFirstStep(CancellationToken step) => _ready.Task.WaitAsync(step);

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
        var ticket = host.Submit(input.Id,input.Serial,plan,options:options);
        using var cancel = token.Register(ticket.Cancel);
        try
        {
            // Persist and publish the run identity before the first event. In
            // particular, a late "running" must never replace an entry pause.
            persistRunId(ticket.Id);
            if (!token.IsCancellationRequested) publish?.Invoke(ticket);
        }
        catch
        {
            ticket.Cancel();
            await ticket.Completion.ConfigureAwait(false);
            throw;
        }
        if (!token.IsCancellationRequested) _ready.TrySetResult();
        return await ticket.Completion.ConfigureAwait(false);
    }
}
