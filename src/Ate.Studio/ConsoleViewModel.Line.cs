using SimpleSharp.Gui.Mvvm;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private readonly Dictionary<string, Task> _lineTasks = [];
    private readonly Dictionary<string, string> _serials = [];
    private readonly Dictionary<string, string> _states = [];
    private ILineSession? _line;
    private Task<ILineSession>? _opening;
    private string _selected = "A";
    public bool Engineer { get; }
    public bool CanEngineer => CanOperate && Engineer;
    public string SlotA => Slot("A");
    public string SlotB => Slot("B");
    public string SlotC => Slot("C");
    public string SlotD => Slot("D");
    private string Slot(string id) => $"{id}     {_serials.GetValueOrDefault(id, "待扫码")}     {_states.GetValueOrDefault(id)}";
    [Observable] private bool _lineOpen;
    [Observable] private bool _lineReady;
    [Observable] private bool _canLoad;
    [Observable] private bool _canRetest;
    [Observable] private bool _canAbort;
    [Observable] private string _lineStatus = "";
    [Observable] private string _slotTitle = "工位 A";
    [Observable] private string _scan = "";
    public bool LineIdle => LineReady && _lineTasks.Count == 0;

    [Command]
    private void Line()
    {
        if (!CanOperate || !CheckRevision()) return;
        LineOpen = Busy = true;
        _serials.Clear();
        _states.Clear();
        SelectSlot("A");
        LineStatus = "正在连接仿真工位…";
        var release = _catalogState.Active;
        var script = _batchScript;
        _opening = Task.Run<ILineSession>(async () => script == null
            ? await LineSession.OpenAsync(_storage, release, Engineer)
            : new ScriptLine(_storage, script, Engineer));
        Pending = FinishOpening(_opening);
    }

    private async Task FinishOpening(Task<ILineSession> opening)
    {
        try
        {
            var line = await opening.ConfigureAwait(false);
            _dispatcher.TryPost(() =>
            {
                _line = line;
                _opening = null;
                LineReady = true;
                LineStatus = "点选工位，扫码或输入并确认。C、D 均有编号后可以协调运行。";
                RefreshLine();
            });
        }
        catch (Exception error)
        {
            _dispatcher.TryPost(() => { _opening = null; LineOpen = Busy = false; Message = error.Message; });
        }
    }

    [Command] private void SlotOne() => SelectSlot("A");
    [Command] private void SlotTwo() => SelectSlot("B");
    [Command] private void SlotThree() => SelectSlot("C");
    [Command] private void SlotFour() => SelectSlot("D");
    private void SelectSlot(string id)
    {
        HideKeyboard?.Invoke();
        _selected = id;
        SlotTitle = $"工位 {id}";
        Scan = "";
        RefreshLine();
    }

    private void RefreshLine()
    {
        foreach (string id in new[] { "A", "B", "C", "D" }) OnPropertyChanged("Slot" + id);
        OnPropertyChanged(nameof(LineIdle));
        CanLoad = LineReady && !_lineTasks.ContainsKey(_selected);
        CanRetest = CanLoad && Engineer && _states.ContainsKey(_selected);
        CanAbort = LineReady && _lineTasks.ContainsKey(_selected);
    }

    [Command]
    public void Assign()
    {
        if (!CanLoad) return;
        string sn = Scan.Trim();
        if (sn.Length is 0 or > 48 || sn.Any(char.IsControl) ||
            _serials.Any(x => x.Key != _selected && string.Equals(sn, x.Value, StringComparison.OrdinalIgnoreCase)))
        { LineStatus = "序列号为空、过长或其他工位正在使用。"; HideKeyboard?.Invoke(); return; }
        _serials[_selected] = sn;
        _states.Remove(_selected);
        LineStatus = $"已装载  {_selected}    {sn}";
        Scan = "";
        HideKeyboard?.Invoke();
        RefreshLine();
    }

    [Command] private void StartSlot() => RunSlot(false);
    [Command] private void RetestSlot() => RunSlot(true);
    private void RunSlot(bool retest)
    {
        if (!CanLoad || _line == null) return;
        if (Scan.Length != 0) { LineStatus = "请先确认新序列号。"; return; }
        try { Track(_selected, _line.Start(_selected, _serials.GetValueOrDefault(_selected, ""), retest)); }
        catch (Exception error) { LineStatus = error.Message; }
    }

    [Command]
    private void Coordinate()
    {
        if (!LineReady || _line == null) return;
        if (Scan.Length != 0) { LineStatus = "请先确认新序列号。"; return; }
        try
        {
            var runs = _line.Coordinate(_serials.GetValueOrDefault("C", ""), _serials.GetValueOrDefault("D", ""));
            Track("C", runs[0]);
            Track("D", runs[1]);
        }
        catch (Exception error) { LineStatus = error.Message; }
    }

    private void Track(string station, Task<TestRunResult> task)
    {
        _states[station] = "运行中";
        LineStatus = $"已接纳工位 {station}";
        _lineTasks.Add(station, Watch(station, task));
        RefreshLine();
    }

    private async Task Watch(string station, Task<TestRunResult> task)
    {
        string state, detail;
        try
        {
            var r = await task.ConfigureAwait(false);
            state = r.State != TestRunState.Completed ? r.State.ToString() : !r.EvidenceComplete ? "待复核" :
                r.Verdict == TestVerdict.Pass ? "合格" : r.Verdict == TestVerdict.Fail ? "超限" : "待复核";
            detail = $"工位 {station}    {r.DutId}    {state}";
        }
        catch (OperationCanceledException) { state = "已取消"; detail = $"工位 {station} 已取消"; }
        catch (Exception error) { state = "异常"; detail = error.Message; }
        _dispatcher.TryPost(() =>
        {
            _states[station] = state;
            _line!.Retire(station);
            _lineTasks.Remove(station);
            LineStatus = detail;
            if (!_line.Rotation.IsCompletedSuccessfully && _lineTasks.Count == 0)
            {
                LineReady = false;
                LineStatus = "正在保留审计记录并切换仿真存储区…";
                Pending = ObserveRotation(_line.Rotation);
            }
            RefreshLine();
        });
    }

    private async Task ObserveRotation(Task rotation)
    {
        string status = "已切换仿真存储区，可继续换件。";
        try { await rotation.ConfigureAwait(false); }
        catch (Exception error) { status = "存储切换失败，请结束会话。 " + error.Message; }
        _dispatcher.TryPost(() => { LineReady = true; LineStatus = status; RefreshLine(); });
    }

    [Command] private void CancelSlot()
    {
        try { _line?.Cancel(_selected); LineStatus = "等待实际退场…"; }
        catch (Exception error) { LineStatus = error.Message; }
    }

    [Command] private void LeaveLine()
    {
        if (!LineIdle || _line == null) return;
        HideKeyboard?.Invoke();
        LineReady = false;
        RefreshLine();
        var line = _line;
        _line = null;
        Pending = Task.Run(async () =>
        {
            string result = "连续会话已结束，记录可在历史中查询。";
            try { await line.DisposeAsync(); }
            catch (Exception error) { result = error.Message; }
            _dispatcher.TryPost(() => { LineOpen = Busy = false; Message = result; });
        });
    }

    public async Task ShutdownAsync()
    {
        CancelManagedCheck();
        Stop();
        var opening = _opening;
        var line = _line;
        var tasks = _lineTasks.Values.ToArray();
        foreach (var id in _lineTasks.Keys) line?.Cancel(id);
        await Pending.ConfigureAwait(false);
        _reviewStop.Cancel();
        await _reviewWork.ConfigureAwait(false);
        _manual?.Dispose();
        _manual = null;
        if (opening?.IsCompletedSuccessfully == true) line = opening.Result;
        await Task.WhenAll(tasks).ConfigureAwait(false);
        if (line != null) await line.DisposeAsync().ConfigureAwait(false);
    }
}
