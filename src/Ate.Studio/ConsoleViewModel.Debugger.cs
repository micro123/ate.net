using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed record DebugRow(int Id, string Kind, string Expression, string Value);

public sealed partial class ConsoleViewModel
{
    private readonly List<SourceBreakpoint> _breakpoints = [];
    private readonly List<string> _watches = [];
    [Observable] private int _debugRowId;
    [Observable] private string _pointCondition = "";
    [Observable] private string _watchExpression = "";
    [Observable] private string _debugSummary = "";
    public DebugRow[] DebugRows { get; private set; } = [];
    internal ScriptPause? LastPause { get; private set; }

    internal int[] Markers(int index) => _breakpoints.Count == 0
        ? [BreakpointAt(index)] : _breakpoints.Where(p => p.File == FileName(index)).Select(p => p.Line).ToArray();

    [Command] private void ShowBreakpoints() => DockRequested?.Invoke("points");

    private void RefreshDebugger(ScriptPause? pause = null)
    {
        LastPause = pause;
        DebugRows = [.. _breakpoints.Select((p, i) => new DebugRow(i + 1,
                $"{p.File}:{p.Line}", p.Condition.Length == 0 ? "始终中断" : p.Condition,
                pause?.File == p.File && pause.Line == p.Line ? pause.Reason : "")),
            .. _watches.Select((w, i) => new DebugRow(65 + i, "监视", w, pause?.Watches.ElementAtOrDefault(i) ?? "等待暂停"))];
        DebugSummary = _breakpoints.Count == 0 ? "无固定断点，F5 使用当前断点行" : $"{_breakpoints.Count} 个固定断点    /    {_watches.Count} 个监视";
        OnPropertyChanged(nameof(DebugRows));
    }

    private void SelectDebugRow()
    {
        if (DebugRowId > 0 && DebugRowId <= _breakpoints.Count)
        {
            var point = _breakpoints[DebugRowId - 1];
            PointCondition = point.Condition;
            if (!Busy && point.File == DocumentName) BreakLine = point.Line.ToString();
        }
        else if (DebugRowId >= 65 && DebugRowId - 65 < _watches.Count)
            WatchExpression = _watches[DebugRowId - 65];
    }

    [Command] private void LocateBreakpoint()
    {
        if (DebugRowId < 1 || DebugRowId > _breakpoints.Count || (Busy && !ScriptPaused)) return;
        var point = _breakpoints[DebugRowId - 1];
        if (FileIndex(point.File) < 0) { ScriptStatus = "文件已移除。"; return; }
        EditScript(FileIndex(point.File));
        if (!Busy)
        {
            BreakLine = point.Line.ToString();
            PointCondition = point.Condition;
        }
        LocateSource?.Invoke(point.Line);
    }

    internal void ToggleLine(int line)
    {
        if (!CanDebugScript) return;
        var index = _breakpoints.FindIndex(p => p.File == DocumentName && p.Line == line);
        if (index < 0)
        {
            if (_breakpoints.Count == 64) { ScriptStatus = "最多 64 个断点。"; return; }
            BreakLine = line.ToString();
            _breakpoints.Add(new(DocumentName, line));
            RefreshDebugger();
            DebugRowId = _breakpoints.Count;
            PointCondition = "";
            ScriptStatus = $"{DocumentName}    固定断点 L{line}";
        }
        else RemovePoint(index);
        RememberWorkspace();
    }

    private void RemovePoint(int index)
    {
        var point = _breakpoints[index];
        _breakpoints.RemoveAt(index);
        if (_fileLines.GetValueOrDefault(point.File) == point.Line.ToString()) _fileLines[point.File] = "";
        if (point.File == DocumentName && BreakLine == point.Line.ToString()) BreakLine = "";
        DebugRowId = 0;
        PointCondition = "";
        RefreshDebugger();
        ScriptStatus = $"已清除 {point.File}:{point.Line}。";
    }

    [Command] private void ApplyPoint() => StudioAction(() =>
    {
        if (!CanDebugScript || !int.TryParse(BreakLine, out int line) || line <= 0 || line > ScriptSource.Count(c => c == '\n') + 1)
            throw new InvalidDataException("请输入当前 JS 文件的有效断点行。");
        if (PointCondition.Length > 256) throw new InvalidDataException("条件最多 256 字符。");
        var point = new SourceBreakpoint(DocumentName, line, PointCondition.Trim());
        int index = _breakpoints.FindIndex(p => p.File == DocumentName && p.Line == line);
        if (index < 0)
        {
            if (_breakpoints.Count == 64) throw new InvalidDataException("最多 64 个断点。");
            index = _breakpoints.Count;
            _breakpoints.Add(point);
        }
        else _breakpoints[index] = point;
        RefreshDebugger();
        DebugRowId = index + 1;
        ScriptStatus = $"已设置 {DocumentName}:{line}。";
        RememberWorkspace();
    });

    [Command] private void AddWatch() => StudioAction(() =>
    {
        string expression = WatchExpression.Trim();
        if (expression.Length is < 1 or > 256 || _watches.Count >= 16 || _watches.Contains(expression))
            throw new InvalidDataException("最多 16 个不重复的监视表达式，每个 1 至 256 字符。");
        _watches.Add(expression);
        RefreshDebugger();
        DebugRowId = _watches.Count + 64;
        WatchExpression = "";
        RememberWorkspace();
    });

    [Command] private void DeleteDebugRow() => StudioAction(() =>
    {
        if (DebugRowId >= 1 && DebugRowId <= _breakpoints.Count) RemovePoint(DebugRowId - 1);
        else if (DebugRowId >= 65 && DebugRowId - 65 < _watches.Count)
        {
            _watches.RemoveAt(DebugRowId - 65);
            DebugRowId = 0;
            WatchExpression = "";
            RefreshDebugger();
        }
        else throw new InvalidOperationException("请先选择断点或监视。");
        RememberWorkspace();
    });

    [Command] private void DebugScript()
    {
        if (ScriptPaused) ResumeScript();
        else ExecuteScripts(true, debug: true);
    }
    [Command] private void StepScript() => ContinueScript(DebugAction.Into);
    [Command] private void StepOver() => ContinueScript(DebugAction.Over);
    [Command] private void StepOut() => ContinueScript(DebugAction.Out);
    [Command] private void ResumeScript() => ContinueScript(DebugAction.Resume);
    private void ContinueScript(DebugAction step)
    {
        if (!ScriptPaused) return;
        ScriptPaused = false;
        ScriptStatus = "调试中…";
        _pauseCommand?.TrySetResult(step);
    }

    private Task<DebugAction> PauseScript(ScriptPause pause, CancellationToken token)
    {
        var gate = new TaskCompletionSource<DebugAction>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.TryPost(() =>
        {
            if (token.IsCancellationRequested) { gate.TrySetCanceled(); return; }
            _pauseCommand = gate;
            ScriptPaused = true;
            EditScript(FileIndex(pause.File));
            RefreshDebugger(pause);
            ScriptStatus = $"已暂停    {pause.File}  L{pause.Line}    {pause.Reason}";
            string watches = string.Join("\n", _watches.Zip(pause.Watches, (w, v) => $"{w} = {v}"));
            ScriptOutput = $"调用栈    {pause.Stack}\n" + (watches.Length == 0 ? "" : $"\n监视\n{watches}\n") +
                $"\n局部变量与对象\n{pause.Variables}";
            ScriptHelp = $"第 {pause.Line} 行    ▶    " + ScriptSource.Split('\n')[pause.Line - 1].Trim();
            DockRequested?.Invoke("output");
            LocateSource?.Invoke(pause.Line);
        });
        return gate.Task;
    }
}
