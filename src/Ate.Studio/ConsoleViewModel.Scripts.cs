using System.Diagnostics;
using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private ScriptProject? _savedScripts, _scripts;
    private int _scriptIndex = 2, _scriptStation;
    private string _scriptFolder = "";
    private int _scriptVersion;
    private ScriptRelease? _batchScript;
    [Observable] private bool _scriptMode;
    public string ReadingHeader => ScriptMode ? "通过 / 执行" : "RMS  /  V";
    public string ChannelSummary => ScriptMode ? "每个工位独立的 JavaScript 模拟会话" : "A / B     M01  共享          C     M02          D     M03";

    public void UsePublishedProject(string name)
    {
        if (!CanOperate) throw new InvalidOperationException("请先返回监控。");
        ActivateScript(ScriptRelease.Latest(_storage, name) ?? throw new InvalidDataException("没有已发布的脚本版本。"));
    }

    private void ActivateScript(ScriptRelease? release)
    {
        _batchScript = release;
        ScriptMode = release != null;
        _disconnect = false;
        _loadFault = LoadFault.None;
        Mode = ScriptMode ? "脚本仿真" : "正常仿真";
        foreach (var station in _stations) station.SelectMeter(ScriptMode);
        foreach (string property in new[] { nameof(ReadingHeader), nameof(ChannelSummary), nameof(ProgramTitle),
            nameof(Limit), nameof(ActiveFlow), nameof(ActiveRules) }) OnPropertyChanged(property);
        ResetBatch();
    }

    [Command] private void UseReleased()
    {
        if (!Engineer || Busy || !StudioOpen || _scripts == null) return;
        try
        {
            if (SelectedFolder() != _scriptFolder) throw new IOException("请先打开目标工程。");
            var release = ScriptRelease.Latest(_storage, Path.GetFileName(_scriptFolder))
                ?? throw new InvalidDataException("请先发布脚本。");
            if (release.Version != _scriptVersion) throw new InvalidOperationException("版本已变化，请重新打开。");
            HideKeyboard?.Invoke();
            ActivateScript(release);
            StudioOpen = EngineeringOpen = false;
        }
        catch (Exception e) { ScriptStatus = e.Message; }
    }
    private string ScriptRoot => Path.Combine(_storage, "projects");
    [Observable] private bool _studioOpen;
    [Observable] private string _projectName = "LoadSweep";
    [Observable] private string _scriptTitle = "";
    [Observable] private string _scriptSource = "";
    [Observable] private string _scriptOutput = "";
    [Observable] private string _scriptHelp = "";
    [Observable] private string _scriptStatus = "";
    [Observable] private string _scriptTarget = "工位 A";
    [Observable] private bool _scriptDirty;

    public void OpenStudio(bool laboratory = false)
    {
        if (!Engineer || Busy || StudioOpen || !(AtHome || EngineeringOpen)) return;
        if (!CatalogAvailable) { ScriptStatus = "旧操作台目录损坏，仍可编辑和导出脚本工程。"; }
        HideKeyboard?.Invoke();
        StudioOpen = true;
        if (_scripts != null) return;
        if (laboratory)
        {
            ProjectName = "VirtualLab";
            LoadScripts(!Directory.Exists(SelectedFolder()), Templates.Laboratory(Templates.Demo()));
            EditScript(0);
            BreakLine = "5";
            RememberWorkspace();
        }
        else if (!RestoreWorkspace()) LoadScripts(create: !Directory.Exists(Path.Combine(ScriptRoot, ProjectName)));
    }

    [Command] private void Studio() => OpenStudio();
    [Command] private void LeaveStudio()
    {
        if (Busy) return;
        HideKeyboard?.Invoke();
        StudioOpen = false;
    }

    private string SelectedFolder()
    {
        string name = ProjectName.Trim();
        return Path.Combine(ScriptRoot, ScriptRelease.ValidName(name));
    }

    [Command] private void NewScripts() => LoadScripts(true);
    [Command] private void OpenScripts() => LoadScripts(false);
    private void LoadScripts(bool create, ScriptProject? template = null)
    {
        if (!StudioOpen || Busy || !Engineer) return;
        HideKeyboard?.Invoke();
        try
        {
            if (ManualConnected) throw new IOException("请先断开手动仪器连接。");
            if (ScriptDirty) throw new IOException("请先保存当前更改，或点“还原”恢复已载入版本。");
            string folder = SelectedFolder();
            if (create) (template ?? Templates.Example()).Create(folder);
            var source = ScriptProject.Read(folder);
            var latest = ScriptRelease.Latest(_storage, Path.GetFileName(folder));
            _scriptVersion = latest?.Version ?? 0;
            _publishedSource = latest?.Source;
            _scriptFolder = folder;
            _specSource = null;
            _operatorSource = null;
            Bench = null;
            MatrixDraft = "";
            EditingProduct = false;
            _productIndex = 0;
            MatrixId = SpecItemId = 0;
            Routing = ConfiguringInstrument = false;
            _undo.Clear();
            _historyVersion = _scriptVersion;
            VersionLabel = _historyVersion == 0 ? "未发布" : $"选择 v{_historyVersion}";
            DebugRowId = 0;
            PointCondition = WatchExpression = "";
            _breakpoints.Clear();
            _watches.Clear();
            RefreshDebugger();
            _fileLines.Clear();
            _fileLines["flow.js"] = "3";
            _savedScripts = _scripts = source;
            RefreshPlugins(true);
            EditScript(2);
            ScriptOutput = source.Lab != null
                ? "可在序列中编辑步骤与产品规格，在 lab.json 配置设备、接线和故障。空白工程可先安装示例库。"
                : "选中工位后点“运行仿真”。示例按负载阶梯测量电压，D 站会触发偏差复核。";
            ScriptStatus = "已载入    " + Path.GetFileName(folder) + "    ·    仅运行可信的本地模拟脚本";
        }
        catch (Exception error) { ScriptStatus = error.Message; }
    }

    [Command] private void DriverTab() => EditScript(0);
    [Command] private void ItemsTab() => EditScript(1);
    [Command] private void FlowTab() => EditScript(2);

    private void EditScript(int index)
    {
        if (_scripts == null || index < 0 || index >= FileCount || (Busy && !ScriptPaused)) return;
        HideKeyboard?.Invoke();
        ActiveFile = _scriptIndex = index;
        BreakLine = _fileLines.GetValueOrDefault(FileName(index), "");
        _loadingSource = true;
        try { ScriptSource = _scripts.Source(index); }
        finally { _loadingSource = false; }
        RememberWorkspace();
        ScriptHelp = index switch
        {
            2 when _scripts.Lab?.Contains("\"SdkVersion\"") == true => "SDK 1.0    await ate.device(role).read(command, argument, options) 或 await ate.sequence()。",
            0 when _scripts.Lab != null => "驱动函数 (command, argument, station, route, dut)    返回读数或含采样的对象。",
            1 when _scripts.Lab != null => "evaluate(item, raw, argument, samples)    返回判定数值。无波形时 samples 为 null。",
            0 => "exchange(command, argument, station)    返回模拟读数。模块变量在本次运行中保留。",
            1 => "evaluate(item, raw, argument)    返回用于上下限比较的有限数值。",
            3 => "设备路由、DUT、参数与规格矩阵。流程可用 yield* recipe() 执行可视化序列。",
            >= 4 => "通过 require 引用工程文件。模块使用 module.exports，JSON 载入为对象，文本按 UTF-8 读取。",
            _ => "yield test(名称, 指令, 参数, 测试项, 单位, 下限, 上限)    返回 value、pass 和 raw。"
        };
        UpdateScriptTitle();
        DockRequested?.Invoke(FileName(index));
    }

    private void UpdateScriptTitle()
    {
        if (_scripts == null) return;
        HasScriptVersion = _scriptVersion > 0;
        ScriptDirty = _savedScripts != _scripts;
        RefreshFileNames();
        if (Dependencies != null && !ReferenceEquals(Dependencies.Source, _scripts)) SetDependencies(null);
        UpdateTools();
        RefreshVariables();
        RefreshSpecifications();
        UpdateInstruments();
        RefreshNetwork();
        ResetOperator();
        RefreshPlugins();
        DocumentsChanged?.Invoke();
        ProjectInfo = Path.GetFileName(_scriptFolder);
        DocumentInfo = $"{FileName(_scriptIndex)}    /    {ScriptSource.Count(c => c == '\n') + 1} 行    /    UTF-8";
        if (Bench == null || Bench.Source != _scripts.Lab)
        {
            Bench = new BenchSnapshot(_scripts.Lab, this);
            ResetBenchSetup();
            OnPropertyChanged(nameof(Bench));
            OnPropertyChanged(nameof(LabInfo));
            OnPropertyChanged(nameof(ProjectTree));
        }
        string version = _scriptVersion == 0 ? "未发布" : $"已发布 v{_scriptVersion}";
        ScriptTitle = $"{ProjectInfo} {version} / {FileName(_scriptIndex)}{(ScriptDirty ? " · 未保存" : "")}";
    }

    private void UpdateScript()
    {
        if (_scripts == null || Busy) return;
        if (_loadingSource) return;
        PushUndo();
        _scripts = _scripts.WithSource(_scriptIndex, ScriptSource);
        UpdateScriptTitle();
    }

    [Command] private void RevertScripts()
    {
        if (_savedScripts == null || Busy) return;
        PushUndo();
        _scripts = _savedScripts;
        EditScript(Math.Min(_scriptIndex, FileCount - 1));
        ScriptStatus = "工程文件均已恢复至上次载入或保存状态。";
    }

    [Command] private void SaveScripts()
    {
        if (_scripts == null || _savedScripts == null || !StudioOpen || Busy || !Engineer) return;
        HideKeyboard?.Invoke();
        try
        {
            if (SelectedFolder() != _scriptFolder) throw new IOException("工程名已改动，请先还原名称或打开目标工程。");
            _scripts.Save(_scriptFolder, _savedScripts);
            _savedScripts = _scripts;
            UpdateScriptTitle();
            ScriptStatus = "已保存    " + ScriptTitle;
        }
        catch (Exception error) { ScriptStatus = error.Message; }
    }

    [Command] private void ProjectFolder()
    {
        if (!StudioOpen || !Engineer || Busy) return;
        try
        {
            Directory.CreateDirectory(ScriptRoot);
            Process.Start(new ProcessStartInfo(ScriptRoot) { UseShellExecute = true });
        }
        catch (Exception e) { ScriptStatus = e.Message; }
    }

    [Command] private void NextTarget()
    {
        if (Busy) return;
        if (ManualConnected) { ScriptStatus = "请先断开手动仪器连接。"; return; }
        _scriptStation = (_scriptStation + 1) % _stations.Length;
        ScriptTarget = "工位 " + _stations[_scriptStation].Id;
        RefreshVariables();
        RefreshSpecifications();
        UpdateInstruments();
    }
    [Command] private void PublishScripts() => ExecuteScripts(false, publish: true);
    [Command] private void CheckScripts() => ExecuteScripts(false);
    [Command] private void RunScripts() => ExecuteScripts(true);

    private void ExecuteScripts(bool run, bool publish = false, bool debug = false)
    {
        if (_scripts == null || Busy || !Engineer || !StudioOpen) return;
        HideKeyboard?.Invoke();
        if (ManualConnected) { ScriptStatus = "请先断开手动仪器连接。"; return; }
        var source = _scripts;
        DebugPoint? point = null;
        if (debug)
        {
            if (!IsScript(FileName(_scriptIndex))) { ScriptStatus = "请先选择 JS 文件。"; return; }
            var points = _breakpoints.ToArray();
            if (points.Length == 0 && int.TryParse(BreakLine, out int line)) points = [new(FileName(_scriptIndex), line)];
            if (points.Length == 0) { ScriptStatus = "请用 F9 设置断点，或输入断点行。"; return; }
            foreach (var p in points)
            {
                int index = _scripts.Find(p.File);
                if (index >= 0 && p.Line > 0 && p.Line <= _scripts.Source(index).Count(c => c == '\n') + 1) continue;
                ScriptStatus = $"{p.File}:{p.Line}  断点超出文件范围。请在断点与监视中删除。";
                return;
            }
            point = new(new(points, [.. _watches]), PauseScript);
            RefreshDebugger();
        }
        RememberWorkspace();
        try
        {
            if (SelectedFolder() != _scriptFolder) throw new IOException("请先打开目标工程。");
            if (publish && ScriptDirty) throw new IOException("发布前请保存全部文件。");
            if (ScriptProject.Read(_scriptFolder) != _savedScripts) throw new IOException("磁盘内容已变更，请核对后重新打开。");
        }
        catch (Exception e) { ScriptStatus = e.Message; return; }
        string station = _stations[_scriptStation].Id, serial = _stations[_scriptStation].Serial;
        Busy = CanStop = true;
        ScriptOutput = "";
        string name = Path.GetFileName(_scriptFolder);
        ScriptStatus = publish ? "正在检查并发布…" : run ? "正在运行脚本快照…" : "正在检查入口与首项…";
        _cancel = new();
        var token = _cancel.Token;
        Action<int>? pointer = null;
        if (SequenceOpen && run)
        {
            RecipeExecuting?.Invoke(0);
            pointer = number => _dispatcher.TryPost(() =>
            {
                if (SequenceOpen && Busy) RecipeExecuting?.Invoke(number);
            });
        }
        Pending = Task.Run(async () =>
        {
            string status, output;
            ScriptRelease? published = null;
            try
            {
                if (publish)
                {
                    published = Publisher.Publish(_storage, name, _scriptVersion, source, token);
                    status = $"已发布 {name} v{published.Version}";
                    output = $"已发布    {name} v{published.Version}    {published.Digest[..12]}\n\n请在 Studio 导出运行包并在 Runner 中打开。";
                }
                else if (run)
                {
                    var execution = await ScriptBench.RunAsync(_storage, source, station, serial, token, name, point, pointer);
                    var result = execution.Result;
                    output = string.Join("\n\n", ScriptBench.Describe(result));
                    status = $"{station}    {result.State}    {result.Verdict}    ·    {result.Steps.Count} 步    ·    已记录到历史";
                }
                else
                {
                    ScriptBench.Check(source, station, serial, token);
                    status = "入口与首项检查通过";
                    output = "已载入三个模块并验证首个请求。请运行仿真验证驱动、测试项及后续分支。";
                }
            }
            catch (Exception e)
            {
                status = token.IsCancellationRequested ? "已取消" : "脚本检查或执行失败";
                output = e.Message;
            }
            _dispatcher.TryPost(() =>
            {
                if (published != null)
                {
                    _publishedSource = published.Source;
                    _historyVersion = _scriptVersion = published.Version;
                    VersionLabel = _historyVersion == 0 ? "未发布" : $"选择 v{_historyVersion}";
                    UpdateScriptTitle();
                }
                ScriptPaused = false;
                _pauseCommand = null;
                if (debug) RefreshDebugger();
                ScriptStatus = status;
                ScriptOutput = output;
                Busy = CanStop = false;
                if (debug)
                {
                    EditScript(_scriptIndex);
                    ShowOutput();
                }
                _cancel?.Dispose();
                _cancel = null;
            });
        });
    }
}
