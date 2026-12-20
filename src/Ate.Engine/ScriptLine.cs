using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate;

public interface ILineSession : IAsyncDisposable
{
    Task Rotation { get; }
    Task<TestRunResult> Start(string station, string serial, bool retest);
    Task<TestRunResult>[] Coordinate(string c, string d);
    void Retire(string station);
    void Cancel(string station);
}

public sealed class ScriptLine : ILineSession
{
    private readonly string _storage;
    private readonly ScriptRelease _release;
    private readonly bool _engineer;
    private readonly Guid _campaign = Guid.NewGuid();
    private readonly Dictionary<string, (string Station, Guid? Group)> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (CancellationTokenSource Stop, Task<TestRunResult> Run)> _running = [];
    private bool _closed;
    public Task Rotation => Task.CompletedTask;

    public ScriptLine(string storage, ScriptRelease release, bool engineer)
    {
        if (ScriptRelease.Latest(storage, release.Name) != release) throw new InvalidDataException("请重选脚本版本。");
        _storage = storage;
        _release = release;
        _engineer = engineer;
    }

    private void Validate(string station, string serial, bool retest)
    {
        if (_closed || !StationProfile.ValidId(station) || _running.ContainsKey(station))
            throw new InvalidOperationException("工位不可用。");
        if (serial.Length is 0 or > 48 || serial.Any(char.IsControl) || serial.Trim() != serial)
            throw new ArgumentException("请先录入有效序列号。");
        if (ScriptRelease.Latest(_storage, _release.Name) != _release)
            throw new InvalidOperationException("脚本已有新版本，请结束会话并重新启用。");
        bool used = _seen.TryGetValue(serial, out var previous);
        if (retest && (!_engineer || !used || previous.Station != station || previous.Group == null))
            throw new InvalidOperationException("仅允许工程人员本站复测独立件。");
        if (!retest && used) throw new InvalidOperationException("该序列号已接纳。");
    }

    public Task<TestRunResult> Start(string station, string serial, bool retest)
    {
        Validate(station, serial, retest);
        return Submit(station, serial, retest ? _seen[serial].Group : Guid.NewGuid(), Task.CompletedTask);
    }
    public Task<TestRunResult>[] Coordinate(string c, string d)
    {
        Validate("C", c, false);
        Validate("D", d, false);
        if (StringComparer.OrdinalIgnoreCase.Equals(c, d)) throw new InvalidOperationException("协调组序列号重复。");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pair = new[] { Submit("C", c, null, gate.Task), Submit("D", d, null, gate.Task) };
        gate.SetResult();
        return pair;
    }

    private Task<TestRunResult> Submit(string station, string serial, Guid? group, Task gate)
    {
        var stop = new CancellationTokenSource();
        _seen[serial] = (station, group);
        var run = Task.Run(async () =>
        {
            await gate;
            var batch = await DataFiles.DataExport.Finish(ScriptBench.ExecuteAsync(_storage, _release.Source, [new(station, serial)], _release,
                stop.Token, _ => {}, _release.Name, group: group, campaign: _campaign));
            return batch.Results.Single();
        });
        _running.Add(station, (stop, run));
        return run;
    }
    public void Retire(string station)
    {
        if (_running.TryGetValue(station, out var entry) && entry.Run.IsCompleted)
        {
            _running.Remove(station);
            entry.Stop.Dispose();
        }
    }
    public void Cancel(string station)
    {
        if (_running.TryGetValue(station, out var entry)) entry.Stop.Cancel();
    }
    public async ValueTask DisposeAsync()
    {
        _closed = true;
        var pending = _running.Values.ToArray();
        foreach (var entry in pending) entry.Stop.Cancel();
        try { await Task.WhenAll(pending.Select(p => p.Run)); }
        catch (Exception) { /* Completion is observed separately by each station. */ }
        foreach (var entry in pending) entry.Stop.Dispose();
        _running.Clear();
    }
}
