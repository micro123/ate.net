using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    [Observable] private bool _managedProject;
    [Observable] private string _managedSdkSource = "";
    [Observable] private string _compileSummary = "";
    [Observable] private int _diagnosticId;
    public ManagedDiagnostic[] ManagedDiagnostics { get; private set; } = [];
    private ScriptProject? _managedDraft;
    private ManagedCompiler.EditorSession? _managedEditor;
    private CancellationTokenSource? _liveCheck;
    public string ScriptLanguage => ManagedProject ? "仅仿真    /    C# 12" : "仅仿真    /    JavaScript";
    public string CheckCaption => ManagedProject ? "编译" : "检查";
    public string DependencyCaption => ManagedProject ? "设备 SDK" : "检查依赖";
    public string ModuleGuidance => ManagedProject ? "drivers/ 下的 .cs 文件编入驱动，其余 .cs 编入测试过程。"
        : "支持 js、json、txt 与 csv。目录以 / 结尾时保留原文件名。";

    internal string[] CompleteManaged(int index, string prefix, int start) =>
        ManagedCompiler.Complete(_scripts!, index, start, prefix, _managedEditor);

    [Command] private void GoToDefinition() => EditorRequested?.Invoke("definition");
    [Command] private void ShowSignature() => EditorRequested?.Invoke("signature");
    internal ManagedCompiler.SymbolTarget? InspectManaged(int position) =>
        ManagedProject && _scripts != null && IsScript(DocumentName)
            ? ManagedCompiler.Inspect(_scripts, _scriptIndex, position, _managedEditor) : null;

    private static string ManagedHelp(int index) => index switch
    {
        0 => "实现 IMeterDriver。通过 IInstrument 查询虚拟万用表的电压与电流。",
        1 => "通过强类型电压与电流计算功率。最终判定由宿主根据序列规格完成。",
        2 => "实现 IProcedure.RunAsync。按 points 设置负载，逐次等待设备调用，提交每点读数。",
        3 => "DC/1 使用 supply、load、meter 三类驱动。扫描参数为 A，限值为 V。",
        _ => "公共 C# 源文件，随当前工程编译。"
    };

    [Command] private void ShowManagedSdk()
    {
        if (!ManagedProject) { ScriptStatus = "请先打开 C# 工程。"; return; }
        DockRequested?.Invoke("@sdk");
    }

    [Command] private void ShowManagedErrors()
    {
        if (ManagedProject) DockRequested?.Invoke("errors");
    }

    [Command] internal void LocateDiagnostic()
    {
        if (Busy || _scripts == null || !ManagedProject || ManagedDiagnostics.Length == 0) return;
        var row = ManagedDiagnostics.FirstOrDefault(r => r.Id == DiagnosticId) ?? ManagedDiagnostics[0];
        int index = FileIndex(row.File);
        if (index < 0) { ScriptStatus = row.ToString(); return; }
        EditScript(index);
        if (row.SourceStart is int offset && (uint)offset <= ScriptSource.Length)
        {
            SelectRange?.Invoke(offset, 0);
            ScriptStatus = row.ToString();
            return;
        }
        var lines = ScriptSource.Split('\n');
        int line = Math.Clamp(row.Line, 1, lines.Length);
        int start = lines.Take(line - 1).Sum(s => s.Length + 1) + Math.Clamp(row.Column - 1, 0, lines[line - 1].Length);
        SelectRange?.Invoke(start, 0);
        ScriptStatus = row.ToString();
    }

    internal void CancelManagedCheck()
    {
        _liveCheck?.Cancel();
        _liveCheck?.Dispose();
        _liveCheck = null;
    }

    private void SetManagedDiagnostics(ManagedDiagnostic[] errors)
    {
        ManagedDiagnostics = errors;
        OnPropertyChanged(nameof(ManagedDiagnostics));
        DiagnosticId = errors.Length > 0 ? 1 : 0;
        CompileSummary = errors.Length == 0 ? "未发现编译错误" : $"{errors.Length} 个错误";
    }

    private void RefreshManaged()
    {
        if (ReferenceEquals(_managedDraft, _scripts)) return;
        if (ShowManagedOutput) ScriptOutput = "工程已修改，请按 F6 重新编译。";
        bool change = _managedDraft?.CSharp != _scripts?.CSharp;
        bool binding = change || _managedDraft?.Lab != _scripts?.Lab;
        _managedDraft = _scripts;
        if (binding) _managedEditor = _scripts?.CSharp == true ? new() : null;
        if (change)
        {
            OnPropertyChanged(nameof(ScriptLanguage));
            OnPropertyChanged(nameof(ModuleGuidance));
            OnPropertyChanged(nameof(CheckCaption));
            OnPropertyChanged(nameof(DependencyCaption));
        }
        CancelManagedCheck();
        if (!ManagedProject || _scripts == null)
        {
            if (change) { ManagedSdkSource = ""; SetManagedDiagnostics([]); }
            return;
        }
        SetManagedDiagnostics([]);
        var draft = _scripts;
        var editor = _managedEditor;
        if (binding)
        {
            try { ManagedSdkSource = ManagedSdk.Generate(ManagedContract.Bind(LabPlan.Parse(draft.Lab!))); }
            catch (InvalidDataException error) { ManagedSdkSource = "// " + error.Message; }
        }

        CompileSummary = "正在检查…";
        var check = _liveCheck = new();
        var token = check.Token;
        _ = Task.Run(async () =>
        {
            ManagedDiagnostic[] rows;
            try
            {
                await Task.Delay(450, token);
                ManagedCompiler.Diagnose(draft, token, editor);
                rows = [];
            }
            catch (OperationCanceledException) { return; }
            catch (ManagedCompileError error) { rows = error.Diagnostics; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                rows = [ManagedDiagnostic.Configuration(error)];
            }
            if (token.IsCancellationRequested) return;
            _dispatcher.TryPost(() =>
            {
                if (ReferenceEquals(_liveCheck, check) && ReferenceEquals(_scripts, draft) && !token.IsCancellationRequested)
                    SetManagedDiagnostics(rows);
            });
        });
    }
}
