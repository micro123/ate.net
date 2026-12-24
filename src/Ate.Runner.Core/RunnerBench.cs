using Ate.Scripts;
using Ate.Visual;

namespace Ate.Runner;

// All state transitions run on the host's command dispatcher. Only immutable run
// inputs and the cancellation token cross to the execution workers.
internal sealed class RunnerBench(Action<Action> post, string storage, RunnerLedger? ledger = null)
{
    internal string Storage => storage;
    internal RunnerLedger? Ledger => ledger;
    internal RunPackage? Package { get; private set; }
    internal byte[] PackageBytes { get; private set; } = [];
    internal bool Recovering { get; private set; }
    internal bool Blocked => ledger?.Blocked == true;
    internal string? BlockReason { get; private set; }
    internal bool CanStart => LocalAllowed && !Blocked && !Recovering && BlockReason == null;
    internal void Advance() => Revision++;
    internal void SetBlocked(string reason)
    {
        Advance();
        Status = BlockReason = reason;
        Changed?.Invoke();
    }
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
    internal bool Configuring { get; private set; }
    internal void SetConfiguring(bool active)
    {
        if (active == Configuring) return;
        Configuring = active;
        Advance();
    }
    internal bool Occupied => Jobs.Any(j => j.Preparing || j.Running || j.Finished);
    internal bool LocalAllowed { get; private set; } = true;
    internal bool CanChange => LocalAllowed && !Blocked && !Recovering && !AnyRunning && !AnyReceipt;
    internal bool LoadFailed { get; private set; }
    internal long Revision { get; private set; }
    internal string Status { get; private set; } = "仅装载可信的本地运行包。";
    internal Task Pending => Task.WhenAll(Jobs.Select(j => j.Pending));
    internal event Action? Changed;
    internal event Action<RunnerJob>? JobChanged;
    internal event Action? InterlockChanged;
    internal event Action<NodeEvent>? Reading;
    internal Action<NodeEvent>? LiveReading { get; set; }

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
        Advance();
        LocalAllowed = allowed;
        InterlockChanged?.Invoke();
    }

    internal void Load(string path)
    {
        if (!CanChange) throw new InvalidOperationException("请先结束全部任务并完成签收。");
        RunPackage release;
        byte[] bytes;
        string file;
        try
        {
            file = Path.GetFullPath(path);
            release = RunPackage.Open(file, out bytes).WithStations(Profile);
            PackageLibrary.CheckRuntime(release);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Install(null, Profile, null, "装载失败    " + e.Message);
            return;
        }
        Install(release, Profile, file, bytes:bytes);
    }

    internal void Configure(StationProfile? profile)
    {
        if (!CanChange) throw new InvalidOperationException("请先结束全部任务并完成签收。");
        var copy = profile == null ? null : StationProfile.Decode(profile.Encode());
        Install(Package?.WithStations(copy), copy, LocalFile, LoadFailed ? Status : null, PackageBytes);
    }

    internal void Install(RunPackage? package, StationProfile? profile, string? file, string? error = null,
        byte[]? bytes = null)
    {
        if (!ReferenceEquals(Package,package))
        {
            try { Package?.Dispose(); }
            catch(Exception ex) { SetBlocked("原环境未确认退出，需本机复核。"+ex.Message); throw; }
        }
        foreach (var job in Jobs.Where(j => j.Finished)) job.Handoff();
        Revision++;
        BlockReason = null;
        PackageBytes = bytes ?? [];
        Package = package;
        Profile = profile;
        ProfileHash = profile == null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(profile.Encode()));
        LocalFile = file;
        LoadFailed = error != null;
        Status = error ?? (package == null
            ? profile == null ? "使用运行包默认工位，请打开运行包。" : $"已选择 {profile.Stations.Length} 个工位。打开运行包后校验仪器分配。"
            : Ready(package));
        RunnerJob Create(IEnumerable<string> ids) => new(package!, ids, storage, post, Notify, ValidateInputs, () => CanStart, ledger, PackageBytes)
            { Status = Status };
        Jobs = package == null ? [] : Independent ? Ids.Select(id => Create([id])).ToArray() : [Create(Ids)];
        _stations = Jobs.SelectMany(job => job.Stations).ToDictionary(s => s.Id);
        if (package != null)
        {
            package.Stations.Submitted = (station, id) => post(() =>
            {
                if (Package != package || !_stations.TryGetValue(station, out var row)) return;
                row.RunId = id;
                Notify(row.Job);
            });
            package.Stations.Waiting = (invocation, start) => post(() =>
            {
                if (Package != package || !_stations.TryGetValue(invocation.StationId, out var row)) return;
                row.Wait(invocation.InvocationId, start);
                Notify(row.Job);
            });
        }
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

    internal void Start(RunnerJob job, bool composed = false, Devices.ExecutionSelection? selection = null)
    {
        if (!CanStart || !Jobs.Contains(job)) return;
        PackageLibrary.CheckRuntime(Package!);
        job.Start(Reading, composed, LiveReading, selection);
    }

    internal void Restore(RunPackage original, byte[] bytes, List<RecoveredRun> records)
    {
        Recovering = true;
        Install(original, original.Stations.Profile, null, bytes:bytes);
        foreach (var record in records) this[record.Ticket.Identity.Stations[0].Id].Job.Restore(record);
    }

    internal void Notify(RunnerJob job)
    {
        Advance();
        JobChanged?.Invoke(job);
    }

    internal void Next(RunnerJob job)
    {
        job.NextBatch();
        if (Recovering && !Jobs.Any(j => j.Finished))
        {
            Recovering = false;
            // A temporary copy held for receipt review is never made runnable.
            Install(null, Profile, null);
            return;
        }
        Notify(job);
    }

    internal void StopAll()
    {
        SetLocalAllowed(false);
        foreach (var job in Jobs) job.Stop();
    }
}
