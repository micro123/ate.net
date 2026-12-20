using System.Text;
using Ate.Scripts;
using SimpleSharp.Gui.Binding;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private static readonly string[] DocumentKinds = ["设备驱动", "测试算法", "测试流程", "台架与规格"];
    private PropertyGridSource? _fileProperties;
    [Observable] private bool _canUndoScript;
    [Observable] private bool _canSaveScript;
    [Observable] private bool _canRunScript;
    [Observable] private bool _canDebugScript;
    [Observable] private bool _canPublishScript;
    [Observable] private bool _canExportScript;
    [Observable] private string _documentName = "";
    [Observable] private string _documentKind = "";
    [Observable] private string _documentState = "";
    [Observable] private string _documentBytes = "";
    [Observable] private string _primaryTool = "";
    [Observable] private string _secondaryTool = "";
    [Observable] private string _toolHint = "";
    internal event Action<string>? InsertRequested;
    internal event Action? CloseDocumentRequested;
    internal event Action? ExpandRequested;
    internal event Action? FocusRequested;

    public PropertyGridSource FileProperties => _fileProperties ??= new PropertyGridSource([
        PropertyGridField.Create(nameof(DocumentName), "文件", () => DocumentName),
        PropertyGridField.Create(nameof(DocumentKind), "类型", () => DocumentKind),
        PropertyGridField.Create(nameof(DocumentState), "状态", () => DocumentState),
        PropertyGridField.Create(nameof(DocumentBytes), "UTF-8", () => DocumentBytes),
        PropertyGridField.Create(nameof(BreakLine), "断点行", () => BreakLine, value =>
        {
            if (!CanDebugScript || !int.TryParse(value, out int line) || line < 1 || line > ScriptSource.Count(c => c == '\n') + 1)
                return BindingResult.Fail("break", "请选择可调试的脚本和有效行号。");
            BreakLine = value;
            return BindingResult.Ok;
        })
    ], this);

    internal bool DocumentDirty(int index) => _scripts != null && _savedScripts != null &&
        index >= 0 && index < FileCount && (index == 3 ? _scripts.Lab != _savedScripts.Lab :
            _savedScripts.Find(FileName(index)) is var saved && (saved < 0 || _scripts.Source(index) != _savedScripts.Source(saved)));

    internal bool SaveForClose()
    {
        if (ScriptDirty) SaveScripts();
        return !ScriptDirty;
    }

    private void UpdateCommands()
    {
        var ready = !Busy && StudioOpen && !SequenceOpen && _scripts != null;
        bool same = ready && string.Equals(ProjectName.Trim(), Path.GetFileName(_scriptFolder), StringComparison.Ordinal);
        CanUndoScript = ready && _undo.Count > 0;
        CanSaveScript = same && ScriptDirty;
        CanRunScript = same && !ManualConnected;
        CanDebugScript = CanRunScript && IsScript(FileName(_scriptIndex));
        CanPublishScript = CanRunScript && !ScriptDirty;
        CanExportScript = CanPublishScript && HasScriptVersion && _publishedSource == _scripts;
    }

    private ScriptProject? _publishedSource;

    private void UpdateTools()
    {
        DocumentName = FileName(_scriptIndex);
        DocumentKind = _scriptIndex < 4 ? DocumentKinds[_scriptIndex] : IsScript(DocumentName) ? "公共模块" : "工程资源";
        DocumentState = DocumentDirty(_scriptIndex) ? "已修改" : "已保存";
        DocumentBytes = $"{Encoding.UTF8.GetByteCount(ScriptSource)} B";
        (PrimaryTool, SecondaryTool, ToolHint) = ManagedProject
            ? ("查看设备 SDK", "添加 C# 文件", "Ctrl+Space 补全成员，Ctrl+Shift+Space 查看签名，F12 转到工程或生成的 SDK 定义。")
            : _scriptIndex switch
        {
            0 => ("插入驱动函数", "插入通道校验", "在当前选区插入设备调用示例。请按台架角色修改函数名和通道。"),
            1 => ("插入平均值算法", "插入峰峰值算法", "在当前选区插入波形计算函数。在 evaluate 中调用后才会参与判定。"),
            2 => ("插入测试请求", "插入子流程", "在 flow 生成器内部插入步骤，运行前请核对驱动命令和限值。"),
            >= 4 => ("检查依赖", "添加文件", "在工程模块中管理和检查此文件的引用。"),
            _ => ("设备接线", "序列与产品规格", "编辑台架的设备角色、测试步骤或限值。更改会写入 lab.json 草稿。")
        };
        UpdateCommands();
    }

    [Command] private void ShowProperties() => DockRequested?.Invoke("properties");
    [Command] private void ShowToolbox() => DockRequested?.Invoke("toolbox");
    [Command] private void CloseDocument() => CloseDocumentRequested?.Invoke();
    [Command] private void ExpandProject() => ExpandRequested?.Invoke();
    [Command] private void OpenActiveFile() { EditScript(_scriptIndex); FocusRequested?.Invoke(); }
    [Command] private void UsePrimaryTool() => UseTool(false);
    [Command] private void UseSecondaryTool() => UseTool(true);

    private void UseTool(bool secondary) => StudioAction(() =>
    {
        if (ManagedProject)
        {
            if (secondary) ShowModules(); else ShowManagedSdk();
            return;
        }
        if (_scriptIndex >= 4)
        {
            ShowModules();
            if (!secondary) ShowDependencies();
            return;
        }
        if (_scriptIndex == 3)
        {
            if (secondary) OpenSequence();
            else { ShowLab(); InspectRoute(); }
            return;
        }
        string snippet = (_scriptIndex, secondary) switch
        {
            (0, false) => "function sensor(command, argument, station, route, dut) {\n    return dut.nominal;\n}\n",
            (0, true) => "if (route.Channel !== \"OUT\") throw Error(\"Unknown channel\");\n",
            (1, false) => "function mean(samples) {\n    return samples.reduce((a, b) => a + b, 0) / samples.length;\n}\n",
            (1, true) => "function peakToPeak(samples) {\n    return Math.max(...samples) - Math.min(...samples);\n}\n",
            (2, false) => "yield test(\"输出电压\", \"meter.read\", 0, \"identity\", \"V\", 4.95, 5.05);\n",
            _ => "yield* recipe(\"main\");\n"
        };
        EditScript(_scriptIndex);
        InsertRequested?.Invoke(snippet);
    });
}
