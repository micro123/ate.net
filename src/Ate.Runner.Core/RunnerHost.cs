using System.Text.Json;

namespace Ate.Runner;

internal sealed partial class RunnerHost : IDisposable
{
    internal RunnerInstance Instance { get; }
    internal RunnerBench Bench { get; }
    internal string Mode { get; }
    private readonly LocalControl? _control;
    private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Shutdown => _exit.Task;
    internal void RequestExit() => _exit.TrySetResult();

    internal RunnerHost(RunnerInstance instance, Action<Action> post, StationProfile? profile, string mode)
    {
        Instance = instance;
        Mode = mode;
        Bench = new(post, instance.Storage);
        if (profile != null) Bench.Configure(profile);
        if (mode != "desktop") _control = new LocalControl(this);
    }

    internal string Manage(string[] args)
    {
        switch (args)
        {
            case ["status"]: break;
            case ["exit"]: Bench.StopAll(); break;
            default: throw new ArgumentException("未知本机管理指令。");
        }
        return JsonSerializer.Serialize(new
        {
            RunnerId = Instance.Id, Instance.BootId, Mode, Listening = false,
            Bench.AnyRunning, Bench.AnyReceipt, Bench.Revision, Bench.LocalAllowed,
            Stations = Bench.Ids.Select(id => new { Id = id, Bench[id].State, Bench[id].Job.ReceiptPending })
        });
    }

    public void Dispose() => _control?.Dispose();
}
