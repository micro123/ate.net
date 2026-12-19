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
        Step("05   制作与引用组件", "从序列右键提取同层计算，或点“新建工况组件”编辑功率公式、窗口和限值。试算不写入运行档案。导出 .atelib 后，在其他工程点“添加引用”。", "工程引用");
        Step("06   布置测试页面", "从公开输出选择字段，拖到网格或按回车添加。先放工况表，再放选中行的功率趋势。也可在序列的组件属性里点“插入配套视图”。", "视图设计");
        Step("07   交付与复核", "先设计操作台和报告。Ctrl+S 保存，Ctrl+Shift+B 发布，再用独立 Runner 打开运行包。到运行历史页选择 Runner 查询。", "运行历史");
        Step("界面与仪器联合仿真", "选择直流监视器与万用表模板，在界面步骤中拾取控件或查找候选。预览只打开配套测试面板。F5 在本机 A 工位比较显示值和模拟实测值。", "产品模板");
        Step("储能变流器（PCS）", "从检测方案选择完整工程或小样，核对额定参数后补齐工况。准备清单可定位缺少的记录和证据。F5 只复算已保存记录。旧工程可另存为组件工程，新工程按所选项目检查预编译分析模块。", "检测方案");
        Status = "切换工程时自动保存，退出时确认未保存的修改。Ctrl+Shift+S 可另存为新工程。";
    }
}
