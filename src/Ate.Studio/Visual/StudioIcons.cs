using Ate.Controls;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private static readonly Dictionary<string, string> Pages = new()
    {
        ["测试环境"]="bench", ["测试流程"]="flow", ["测试项库"]="library", ["工程视图"]="dashboard",
        ["测试序列"] = "sequence", ["数值监视"] = "scope", ["流程图"] = "flow", ["积木"] = "blocks",
        ["设备角色"] = "instrument", ["组合设备"] = "bench", ["仪器"] = "instrument", ["台架"] = "bench", ["规格库"] = "limits",
        ["数据流"] = "signal", ["操作台"] = "dashboard", ["视图设计"] = "designer", ["报告"] = "report", ["产品模板"] = "templates", ["检测方案"] = "inspection",
        ["工程引用"] = "library", ["设备扩展"] = "library", ["工程文件"] = "files", ["使用引导"] = "guide", ["运行历史"] = "history"
    };

    private static void Decorate(Button button, string icon)
    {
        DesktopIcons.Attach(button, icon, 20, 9);
        button.Height = 29;
    }

    private Image ToolbarIcons()
    {
        StudioUi.BindTitleBar(Shell);
        DesktopIcons.Command(Shell, "New", "new");
        DesktopIcons.Command(Shell, "Open", "open");
        DesktopIcons.Command(Shell, "Save", "save");
        DesktopIcons.Command(Shell, "Undo", "undo", true);
        DesktopIcons.Command(Shell, "Redo", "redo", true);
        DesktopIcons.Command(Shell, "Target", "station");
        DesktopIcons.Command(Shell, "Run", "play");
        DesktopIcons.Command(Shell, "Step", "into");
        DesktopIcons.Command(Shell, "StepOver", "over");
        DesktopIcons.Command(Shell, "StepOut", "out");
        DesktopIcons.Command(Shell, "DebugLocate", "sequence");
        DesktopIcons.Command(Shell, "DebugProjectView", "dashboard");
        DesktopIcons.Command(Shell, "DebugView", "scope");
        DesktopIcons.Command(Shell, "Stop", "stop");
        DesktopIcons.Command(Shell, "Check", "check");
        DesktopIcons.Command(Shell, "WorkflowMcp", "flow");
        DesktopIcons.Command(Shell, "Publish", "publish");
        DesktopIcons.Command(Shell, "Example", "example");
        DesktopIcons.Command(Shell, "Scripts", "scripts");
        return DesktopIcons.Command(Shell, "Pause", "pause");
    }
}
