using Ate.Scripts;
using Ate.Visual;

namespace Ate.Runner;

// All state transitions run on the host's command dispatcher. Only immutable run
// inputs and the cancellation token cross to the execution workers.
internal sealed class RunnerBench(Action<Action> post, string storage)
{
    internal string Storage => storage;
    internal RunPackage? Package { get; private set; }
    internal string? LocalFile { get; private set; }
    internal StationProfile? Profile { get; private set; }
    internal string? ProfileHash { get; private set; }
    internal OperatorPlan Operation => Package?.Operation ?? OperatorPlan.Default;
    internal bool Independent => Package?.Stations.Independent == true;
    internal string[] Ids => Package?.Stations.Ids.ToArray() ?? [];
    internal string[] ScanOrder => Package?.Stations.ScanOrder.ToArray() ?? [];
    internal RunnerJob[] Jobs { get; private set; } = [];
    private Dictionary<string, RunnerStation> _stations = [];
    internal RunnerStation this[string id] => _stations[id];
    internal bool AnyRunning => Jobs.Any(j => j.Running);
    internal bool AnyReceipt => Jobs.Any(j => j.ReceiptPending);
    internal bool Occupied => Jobs.Any(j => j.Preparing || j.Running || j.Finished);
    internal bool LocalAllowed { get; private set; } = true;
    internal bool CanChange => LocalAllowed && !AnyRunning && !AnyReceipt;
    internal bool LoadFailed { get; private set; }
    internal long Revision { get; private set; }
    internal string Status { get; private set; } = "仅装载可信的本地运行包。";
    internal Task Pending => Task.WhenAll(Jobs.Select(j => j.Pending));
    internal event Action? Changed;
    internal event Action<RunnerJob>? JobChanged;
    internal event Action? InterlockChanged;
    internal event Action<NodeEvent>? Reading;

    internal Task<T> Invoke<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        post(() =>
        {
            try { result.SetResult(action()); }
            catch (Exception error) { result.SetException(error); }
        });
        return result.Task;
    }

    internal void SetLocalAllowed(bool allowed)
    {
        if (LocalAllowed == allowed) return;
        LocalAllowed = allowed;
        InterlockChanged?.Invoke();
    }

    internal void Load(string path)
    {
        if (!CanChange) throw new InvalidOperationException("请先结束全部任务并完成签收。");
        try
        {
            string file = Path.GetFullPath(path);
            var release = RunPackage.Open(file).WithStations(Profile);
            Install(release, Profile, file);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Install(null, Profile, null, "装载失败    " + e.Message);
        }
    }

    internal void Configure(StationProfile? profile)
    {
        if (!CanChange) throw new InvalidOperationException("请先结束全部任务并完成签收。");
        var copy = profile == null ? null : StationProfile.Decode(profile.Encode());
        Install(Package?.WithStations(copy), copy, LocalFile, LoadFailed ? Status : null);
    }

    internal void Install(RunPackage? package, StationProfile? profile, string? file, string? error = null)
    {
        Revision++;
        Package = package;
        Profile = profile;
        ProfileHash = profile == null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(profile.Encode()));
        LocalFile = file;
        LoadFailed = error != null;
        Status = error ?? (package == null
            ? profile == null ? "使用运行包默认工位，请打开运行包。" : $"已选择 {profile.Stations.Length} 个工位。打开运行包后校验仪器分配。"
            : Ready(package));
        RunnerJob Create(IEnumerable<string> ids) => new(package!, ids, storage, post, Notify, ValidateInputs, () => LocalAllowed)
            { Status = Status };
        Jobs = package == null ? [] : Independent ? Ids.Select(id => Create([id])).ToArray() : [Create(Ids)];
        _stations = Jobs.SelectMany(job => job.Stations).ToDictionary(s => s.Id);
        Changed?.Invoke();
    }

    private static string Ready(RunPackage package)
    {
        if (package.Visual?.InspectionPlan() is { } pcs)
            return pcs.Session.Serial.Length == 0 ? "请核对单台 PCS 序列号和记录来源。" : "请录入与试验记录一致的 PCS 序列号。";
        return package.Stations.Independent ? "独立运行，选择工位并扫码。可分别启动、取消和换件。" :
            $"请确认工程版本，录入 {package.Stations.Ids.Length} 件产品的序列号。";
    }

    internal void ValidateInputs(StationInput[] inputs)
    {
        Package!.ValidateInputs(inputs);
        if (Independent && _stations.Values.Any(s => s.Id != inputs[0].Id &&
            string.Equals(s.Serial, inputs[0].Serial, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("该编号已在其他工位，请核对产品。");
    }

    internal void Start(RunnerJob job, bool composed = false)
    {
        if (!LocalAllowed || !Jobs.Contains(job)) return;
        job.Start(Reading, composed);
    }

    internal void Notify(RunnerJob job) => JobChanged?.Invoke(job);

    internal void StopAll()
    {
        SetLocalAllowed(false);
        foreach (var job in Jobs) job.Stop();
    }
}
