using System.Text.Json;
using System.Text.RegularExpressions;
using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed record ProjectEntry(int Id, string Title, ProjectEntry[] Children);

public sealed partial class ConsoleViewModel
{
    private readonly List<(ScriptProject Source, int Index)> _undo = [];
    private bool _loadingSource;
    private int _historyVersion, _stepIndex, _libraryIndex;
    private TaskCompletionSource<DebugAction>? _pauseCommand;
    private string WorkspaceFile => Path.Combine(_storage, "studio.json");
    private sealed record WorkspaceState(string Project, int Document, string BreakLine,
        Dictionary<string, string>? FileLines = null, DebugPlan? Debug = null);
    private readonly Dictionary<string, string> _fileLines = new(StringComparer.Ordinal);

    private void RememberLine()
    {
        if (_scripts != null && _scriptIndex < FileCount && _scriptIndex != 3) _fileLines[FileName(_scriptIndex)] = BreakLine;
    }

    internal int BreakpointAt(int index) => index < FileCount && index != 3 &&
        int.TryParse(_fileLines.GetValueOrDefault(FileName(index)), out int line) ? line : 0;
    [Observable] private bool _sequenceOpen;
    [Observable] private bool _scriptPaused;
    [Observable] private string _breakLine = "3";
    // Plain exports for non-visual consumers. The UI binds to the plan itself.
    public string ProjectTree => string.Join("\n", FileNames.Append(LabInfo));
    public string SequenceTree => _outline.Plan.Tree(_stepIndex);
    public string LabInfo => Bench?.Plan?.Tree() ?? Bench?.Note ?? "";
    public BenchSnapshot? Bench { get; private set; }
    public TimelineEntry[] SequenceEntries { get; private set; } = [];
    [Observable] private string _stepTitle = "";
    [Observable] private string _stepArg = "";
    [Observable] private string _stepLow = "";
    [Observable] private string _stepHigh = "";
    [Observable] private string _stepGroup = "main";
    [Observable] private string _libraryLabel = "";
    [Observable] private string _productAction = "";
    [Observable] private bool _hasScriptVersion;
    [Observable] private string _versionLabel = "";
    [Observable] private int _activeFile;
    [Observable] private string _projectInfo = "";
    [Observable] private string _documentInfo = "";
    internal event Action<string>? DockRequested;
    internal event Action? DocumentsChanged;
    internal string LayoutPath => Path.Combine(_storage, "studio-dock.json");
    internal string DocumentSource(int index) => _scripts?.Source(index) ?? "";
    internal void OpenDocument(int index) => EditScript(index);
    internal void SelectDocument(int index)
    {
        if (index != _scriptIndex && !SequenceOpen) EditScript(index);
    }

    [Command] private void ResetLayout() => DockRequested?.Invoke("reset");
    [Command] private void SaveLayout() => DockRequested?.Invoke("save");
    [Command] private void ShowExplorer() => DockRequested?.Invoke("explorer");
    [Command] private void ShowOutput() => DockRequested?.Invoke("output");
    [Command] private void ShowDebug() => DockRequested?.Invoke("debug");
    [Command] private void ShowLab() => DockRequested?.Invoke("lab");
    [Command] private void ShowVersions() => DockRequested?.Invoke("versions");

    public event Action<int>? LocateSource;
    public Func<string, string?>? ChoosePackagePath { get; set; }

    [Command] private void ExportPackage() => StudioAction(() =>
    {
        if (SelectedFolder() != _scriptFolder || ScriptDirty || _scriptVersion < 1)
            throw new InvalidOperationException("请打开目标工程，保存并发布后再导出。");
        var name = Path.GetFileName(_scriptFolder);
        var published = ScriptRelease.At(_storage, name, _scriptVersion);
        if (published.Source != _scripts || ScriptRelease.Latest(_storage, name) != published ||
            ScriptProject.Read(_scriptFolder) != _savedScripts)
            throw new InvalidOperationException("当前工程与最新发布版不同，请先发布或重新打开。");
        var path = ChoosePackagePath?.Invoke($"{name}-v{_scriptVersion}.atepkg");
        if (path == null) return;
        ScriptOutput = Publisher.Export(_storage, name, _scriptVersion, path);
        ScriptStatus = $"已导出 {name} v{_scriptVersion}，可在 ATE.NET Runner 中打开。";
    });

    internal void RememberWorkspace()
    {
        if (_scripts == null || Busy || !StudioOpen) return;
        try
        {
            File.WriteAllText(WorkspaceFile, JsonSerializer.Serialize(new WorkspaceState(
                Path.GetFileName(_scriptFolder), _scriptIndex, BreakLine, _fileLines, new([.. _breakpoints], [.. _watches]))));
        }
        catch (IOException e) { ScriptStatus = e.Message; }
    }

    private bool RestoreWorkspace()
    {
        if (!File.Exists(WorkspaceFile)) return false;
        try
        {
            var saved = JsonSerializer.Deserialize<WorkspaceState>(File.ReadAllText(WorkspaceFile))!;
            if (saved == null || saved.Document < 0 ||
                !Directory.Exists(Path.Combine(ScriptRoot, ScriptRelease.ValidName(saved.Project)))) return false;
            ProjectName = saved.Project;
            LoadScripts(false);
            if (_scripts == null) return false;
            if (saved.Document >= FileCount) return true;
            if (saved.FileLines != null)
                foreach (var (file, line) in saved.FileLines)
                    if (FileNames.Contains(file)) _fileLines[file] = line ?? "";
            _fileLines[FileName(saved.Document)] = saved.BreakLine ?? "";
            if (saved.Debug is { Points: { Length: <= 64 } points, Watches: { Length: <= 16 } watches })
            {
                foreach (var p in points)
                    if (p is { Condition.Length: <= 256, Line: > 0 } && FileNames.Contains(p.File) &&
                        IsScript(p.File) && !_breakpoints.Any(b => b.File == p.File && b.Line == p.Line)) _breakpoints.Add(p);
                _watches.AddRange(watches.Where(w => w is { Length: > 0 and <= 256 }).Distinct());
                RefreshDebugger();
            }
            EditScript(saved.Document);
            return true;
        }
        catch (Exception) { ProjectName = "LoadSweep"; return false; }
    }

    private void PushUndo()
    {
        if (_scripts == null || _loadingSource) return;
        if (_undo.Count == 64) _undo.RemoveAt(0);
        _undo.Add((_scripts, _scriptIndex));
    }

    [Command] private void UndoChange()
    {
        if (_undo.Count == 0 || Busy) return;
        var old = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _scripts = old.Source;
        EditScript(Math.Min(_scripts.FileCount - 1, old.Index));
        ScriptStatus = "已撤销一步。";
    }
    [Command] private void EmptyProject() => LoadScripts(true, ScriptProject.Empty());
    [Command] private void LabTab() => EditScript(3);
    [Command] private void NewSdk() => LoadScripts(true, Templates.Sdk());
    [Command] private void NewLab() => LoadScripts(true, Templates.Laboratory(Templates.Demo()));
    [Command] private void Differences()
    {
        if (_scripts == null || _savedScripts == null || Busy) return;
        var lines = new List<string>();
        if (!Equals(_scripts.Plugins, _savedScripts.Plugins))
        {
            lines.AddRange((_savedScripts.Plugins?.Entries ?? []).Select(e => "− " + e.Label()));
            lines.AddRange((_scripts.Plugins?.Entries ?? []).Select(e => "+ " + e.Label()));
        }
        for (int i = 0; i < Math.Max(_savedScripts.FileCount, FileCount); i++)
        {
            var name = i < FileCount ? FileName(i) : _savedScripts.FileName(i);
            var a = (_savedScripts.Find(name) is int previous && previous >= 0 ? _savedScripts.Source(previous) : "").Split('\n');
            var b = (_scripts.Find(name) is int current && current >= 0 ? _scripts.Source(current) : "").Split('\n');
            for (int n = 0; n < Math.Max(a.Length,b.Length) && lines.Count < 80; n++)
                if (a.ElementAtOrDefault(n) != b.ElementAtOrDefault(n))
                    lines.Add($"{name}  L{n+1}\n− {a.ElementAtOrDefault(n)}\n+ {b.ElementAtOrDefault(n)}");
        }
        ScriptOutput = lines.Count == 0 ? "与磁盘载入版本一致。" : string.Join("\n\n", lines);
        ScriptStatus = "与上次保存或打开时逐行对照，最多 80 行。";
    }

    [Command] private void PreviousRelease()
    {
        if (_scripts == null || Busy || _scriptVersion < 1) { ScriptStatus = "尚未发布。"; return; }
        _historyVersion = _historyVersion <= 1 ? _scriptVersion : _historyVersion - 1;
        VersionLabel = $"选择 v{_historyVersion}";
        StudioAction(() =>
        {
            var old = ScriptRelease.At(_storage, Path.GetFileName(_scriptFolder), _historyVersion);
            ScriptOutput = $"v{old.Version}    {old.Digest[..12]}\n\n{old.Source.Flow}";
            ScriptStatus = "点“载入版本”放入草稿。保存并重新发布可回退。";
        });
    }
    [Command] private void RestoreRelease() => StudioAction(() =>
    {
        var old = ScriptRelease.At(_storage, Path.GetFileName(_scriptFolder), _historyVersion);
        PushUndo();
        _scripts = old.Source;
        EditScript(2);
        ScriptStatus = $"已载入 v{old.Version} 至草稿，已发布内容保持不变。";
        ScriptOutput = "已载入历史版本，可点“差异”与上次保存的内容对照。";
    });

    [Command] private void LocateError()
    {
        if (ManagedProject && ManagedDiagnostics.Length > 0) { LocateDiagnostic(); return; }
        var match = Regex.Match(ScriptOutput, "(" + string.Join("|", FileNames.OrderByDescending(x => x.Length).Select(Regex.Escape)) + @")(?:[:(]| 第 )(\d+)");
        if (match.Success)
        {
            EditScript(FileIndex(match.Groups[1].Value));
            if (int.TryParse(match.Groups[2].Value, out int row)) LocateSource?.Invoke(row);
            else ScriptStatus = "行号无效。";
        }
        else if (int.TryParse(BreakLine, out int line)) LocateSource?.Invoke(line);
    }

    private void StudioAction(Action action)
    {
        if (!StudioOpen || !Engineer || Busy || _scripts == null) return;
        HideKeyboard?.Invoke();
        try { action(); }
        catch (Exception e) { ScriptStatus = e.Message; }
    }

    [Command] private void OpenSequence() => OpenSequenceAt(0);

    internal void OpenSequenceAt(int index) => StudioAction(() =>
    {
        if (ManualConnected) throw new InvalidOperationException("请先断开手动仪器连接。");
        if (SequenceOpen) return;
        var plan = CurrentLab();
        _stepIndex = index;
        _libraryIndex = 0;
        _sequenceEdits = 0;
        SequenceOpen = true;
        RefreshSequence(plan);
    });
    [Command] private void CloseSequence()
    {
        if (Busy) return;
        HideKeyboard?.Invoke();
        SequenceOpen = false;
        EditScript(3);
    }
    private LabPlan CurrentLab() => LabPlan.Parse(_scripts!.Source(3));
    private void RefreshSequence(LabPlan lab, bool rebuild = true)
    {
        ProductAction = NextSpec(lab) is { } spec ? "套用 " + spec.Product : "无规格预设";
        _stepIndex = Math.Clamp(_stepIndex, 0, Math.Max(0, lab.Sequence.Length - 1));
        SequenceEntries = TimelineEntry.Recipe(lab, _stepIndex, i => StudioAction(() =>
        {
            if (!SequenceOpen) return;
            _stepIndex = i;
            RefreshSequence(CurrentLab());
        }));
        OnPropertyChanged(nameof(SequenceEntries));
        OnPropertyChanged(nameof(SequenceTree));
        var step = lab.Sequence.ElementAtOrDefault(_stepIndex);
        if (step != null) _libraryIndex = Array.FindIndex(lab.Library, i => i.Name == step.Item);
        StepTitle = step == null ? "空序列" : $"步骤 {_stepIndex+1} / {lab.Sequence.Length}    {(step.Enabled ? "启用" : "禁用")}";
        StepArg = FormattableString.Invariant($"{step?.Argument ?? 0:G}");
        StepLow = FormattableString.Invariant($"{step?.Low ?? 0:G}");
        StepHigh = FormattableString.Invariant($"{step?.High ?? 0:G}");
        StepGroup = step?.Group ?? "main";
        ShowLibrary(lab);
        if (rebuild)
        {
            SingleRecipe = true;
            _outline = new(lab);
            _recipeKeys = step == null ? [] : [_stepIndex + 1];
            RecipeChanged?.Invoke(_outline, _stepIndex + 1);
        }
    }
    private void ShowLibrary(LabPlan lab)
    {
        var item = lab.Library.ElementAtOrDefault(_libraryIndex);
        LibraryLabel = item == null ? "请先添加测试项" : $"{item.Name}  /  {item.Unit}    参数 [{item.Min:G}, {item.Max:G}]";
    }

    private static ProductSpec? NextSpec(LabPlan lab)
    {
        if (lab.Products is not { Length: > 0 } products) return null;
        int index = Array.FindIndex(products, p => p.Product == lab.Product);
        return products[(index + 1) % products.Length];
    }

    [Command] private void NextProduct() => StudioAction(() =>
    {
        var lab = CurrentLab();
        var spec = NextSpec(lab) ?? throw new InvalidDataException("请在台架中添加 Products。");
        SetLabProject(_scripts! with { Lab = lab.ApplyProduct(spec.Product).Text() });
        ScriptStatus = "已套用 " + spec.Product + "，请核对各步骤限值后保存。返回编辑器可撤销。";
    });

    [Command] private void NextLibrary() => StudioAction(() =>
    {
        var lab = CurrentLab();
        _libraryIndex = (_libraryIndex + 1) % Math.Max(1,lab.Library.Length);
        ShowLibrary(lab);
    });
    [Command] private void NextStep() => StudioAction(() =>
    {
        var lab = CurrentLab();
        _stepIndex = (_stepIndex + 1) % Math.Max(1,lab.Sequence.Length);
        RefreshSequence(lab);
    });
    [Command] private void AddStep() => ChangeSequence("add");
    [Command] private void UpdateStep() => ChangeSequence("apply");
    [Command] private void DeleteStep() => ChangeSequence("delete");
    [Command] private void ToggleStep() => ChangeSequence("toggle");
    [Command] private void RaiseStep() => ChangeSequence("up");
    [Command] private void InstallLab() => StudioAction(() =>
    {
        if (_scripts != ScriptProject.Empty()) throw new InvalidDataException("仅空白工程可以直接安装示例库。");
        SetLabProject(Templates.Laboratory(Templates.Demo() with { Sequence = [] }));
    });
    private void SetLabProject(ScriptProject project)
    {
        var lab = LabPlan.Parse(project.Source(3));
        project.CheckSize();
        PushUndo();
        if (SequenceOpen) _sequenceEdits = Math.Min(_undo.Count, _sequenceEdits + 1);
        _scripts = project;
        EditScript(3);
        RefreshSequence(lab);
        ScriptStatus = "已写入草稿，返回编辑器后保存。";
    }
    private void ChangeSequence(string op) => StudioAction(() =>
    {
        var lab = CurrentLab();
        var steps = lab.Sequence.ToList();
        int n = _stepIndex;
        if (op is "add" or "apply")
        {
            double Parse(string s) => double.Parse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture);
            var item = lab.Library.ElementAtOrDefault(_libraryIndex) ?? throw new InvalidDataException("请先选择库项目。");
            var step = new RecipeStep(item.Name, Parse(StepArg), Parse(StepLow), Parse(StepHigh), StepGroup);
            if (op == "add") { n = steps.Count; steps.Add(step); }
            else if (steps.Count != 0) steps[n] = step with { Enabled = steps[n].Enabled, Bindings = steps[n].Bindings };
        }
        else if (steps.Count != 0)
        {
            if (op == "up" && n > 0) { (steps[n], steps[n-1]) = (steps[n-1], steps[n]); n--; }
            if (op == "toggle") steps[n] = steps[n] with { Enabled = !steps[n].Enabled };
            if (op == "delete") steps.RemoveAt(n);
        }
        var next = lab with { Sequence = steps.ToArray() };
        next.Validate();
        _stepIndex = n;
        SetLabProject(_scripts! with { Lab = next.Text() });
    });
}
