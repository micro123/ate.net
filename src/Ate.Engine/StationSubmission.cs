using SimpleSharp.TestEngine;

namespace Ate;

// A batch already accepted by Runner owns one durable run per station, even
// when cancellation arrives between saving the snapshot and submitting the
// last station. Do not pass a pre-cancelled token to Submit, which would
// refuse to create the ticket. Hold the first operation until Cancel is wired.
internal sealed class StationSubmission
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task BeforeFirstStep(CancellationToken step) => _ready.Task.WaitAsync(step);

    internal async Task<TestRunResult> Run(TestEngineHost host, StationInput input, CompiledTestPlan plan,
        TestRunOptions options, CancellationToken token, Action<string, Guid>? submitted)
    {
        var ticket = host.Submit(input.Id,input.Serial,plan,options:options);
        using var cancel = token.Register(ticket.Cancel);
        if (!token.IsCancellationRequested) _ready.TrySetResult();
        submitted?.Invoke(input.Id,ticket.Id);
        return await ticket.Completion.ConfigureAwait(false);
    }
}
