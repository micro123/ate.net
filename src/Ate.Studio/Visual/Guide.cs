using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void Guide(ScrollViewer board)
    {
        var panel = new Panel { Padding = new(20), Spacing = 8 };
        board.Content = panel;
        panel.Add(new TextBlock { Text = "从空白工程到运行包", FontSize = 20 });
        void Step(string title, string note, string page)
        {
            panel.Add(Section(title), new TextBlock { Text = note, Wrap = true },
                Row("打开" + page, () => Guard(() => { Page = page; Refresh(); })));
        }
        Step("01   选产品", "选择空白工程后，在工具箱添加扫描，选好通道或负载，再逐项添加测量。也可载入完整模板练习。", "产品模板");
        Step("02   配置仪器", "需要模拟设备时，在仪器页添加设备，试读并应用配置。到台架页拖线连接端子。", "仪器");
        Step("03   搭步骤", "从工具箱拖入步骤，F2 改名，Ctrl+D 禁用。选中容器后添加子步骤。右侧选择输入，设置上下限。", "测试序列");
        Step("04   检查与仿真", "F6 检查，F5 仿真或继续，F8 暂停，F10 单步，Shift+F5 停止。选中日志后按 Ctrl+F 搜索，双击回到步骤。", "流程图");
        Step("05   交付与复核", "先设计操作台和报告。Ctrl+S 保存，Ctrl+Shift+B 发布，再用独立 Runner 打开运行包。到运行历史页选择 Runner 查询。", "运行历史");
        Step("储能变流器（PCS）", "从检测方案选择完整工程或小样，核对额定参数后补齐工况。准备清单可定位缺少的记录和证据。F5 只复算已保存记录，设备读取需要在采集页单独确认。", "检测方案");
        Status = "自动保存已提交的修改。Ctrl+Shift+S 可另存为新工程。";
    }
}
