# 直流监视器与仪器联合仿真

在同一个可视化工程里，向独立的直流监视器输入设定值，驱动模拟电源和电子负载，用模拟万用表核对显示结果。每次启动只操作本票新建的面板，只用本机 A 工位和 Windows x64 交互式桌面。无界面 Runner 运行此例时也会显示面板。

## 本机快速试用

完成下文的 Windows Release 构建后，可从仓库根目录运行以下命令。只需构建 Studio、直流监视器与 GUI 编辑组件。命令显式启用一次临时 Studio 安装，打开示例后不会自动执行。按 F5 才开始联测。

```powershell
python3 tools/validation/check-panel.py --open-studio
```

关闭程序后自动清理临时安装。工程和报告留在当前用户的 `<local-app-data>/Ate.Net/PanelDemo`，再次打开会保留编辑结果。该入口供源码工作区本机试用，使用测试许可说明。正式部署请按下文说明准备发行许可证。

## 在 Studio 编辑和调试

1. 从「产品模板」选择「联合仿真 · 直流监视器与万用表」。选中主序列第二步「等待控件可见」。右侧的「目标控件」列出所有允许的控件，离线也能编辑。先按下文的安装步骤启用本机预览和执行。
2. 点击「拾取控件」，在新开的监视器中点电压输入框。拾取会拦截本次手势。也可点「查找候选」，等预览关闭后再选「设定电压」。只有当前可见且适用于该操作的控件会出现在候选中。例如「已应用」在首次应用前不可见，可直接用下拉框指定。
3. 预览最长 45 秒。在目标窗口按 Esc 或在 Studio 点「停止」可取消拾取。成功选择后，当前有效的属性草稿与拾取结果一起应用，Ctrl+Z 可撤销。这一步只保存控件标识与类型。取消、选错类型或目标退出不会把预览结果写入工程。
4. F6 检查流程，F10 在第一步前暂停，再按 F10 启动面板，F5 继续。确认「报告」末页同时有三项判定、四个记录值和读数区截图。在「运行历史」按工程名查询并选择一条记录，可核对同一次运行的归档、截图和报告。查看报告或历史不会重开面板。
5. Ctrl+S 保存为 `.atevis`，重新打开后用 Ctrl+Shift+B 发布 `.atepkg`。Runner 和无界面 Runner 各自需要启用本机面板。用下面的指令可在两个宿主中复跑同一包。

已有设备工程可在左侧搜索「界面操作」或 `GUI`。将界面操作按顺序插入主序列，保留至少一个启用的设备步骤。每步可以设置 100 至 30000 毫秒的时限。加入界面操作后，工程和运行包需要第 4 版读取器。若已有多工位覆盖配置，先在「工位与仪器」恢复默认配置。

| 界面操作 | 控件和参数 |
| --- | --- |
| 启动直流监视器 | 只启动一次，放在其他界面操作之前 |
| 等待控件可见 | 可等待输入框、应用按钮、读数区、电压、电流或「已应用」 |
| 输入设定值 | 输入框须为空。可连接单位为 V 的上游数值或使用固定值，范围 0 至 30 V，最多六位小数 |
| 点击控件 | 仅可点击「应用设定」 |
| 读取显示值 | 电压或电流，返回值可接同单位的运算、判定和报告 |
| 断言显示范围 | 读取并判断闭区间，支持绑定同单位规格。切换电压与电流后要重新核对手动限值 |
| 截取控件图像 | 读数区或单项读数，最多 16 张。历史中可切换同一次运行的多张图像 |

## 用命令行复跑

下文的尖括号路径均需替换。三个宿主可独立安装。生成、检查和发布示例只需 Studio，运行需要安装 GUI 运行组件并单独启用面板。不要在未授权的实际台架上执行示例。

```powershell
& '<studio>/Ate.Studio.exe' --create-panel-example '<projects>/DcPanel.atevis'
& '<studio>/Ate.Studio.exe' --publish-visual '<projects>/DcPanel.atevis' '<packages>'
& '<runner>/Ate.Runner.exe' --run '<packages>/DcPanel-v1.atepkg' '<runs>/desktop' PANEL-A
& '<headless>/Ate.Runner.Headless.exe' --run '<packages>/DcPanel-v1.atepkg' '<runs>/headless' PANEL-B
```

使用空的发布目录时首包为 v1。再次发布会产生新版本。设定常量 5 V 同时连接到面板输入和模拟电源，点击后才显示结果。电压源有 10 mV 固定偏差，串联 30 mΩ，带载 0.5 A 时再降 15 mV。面板独立模拟 12 mV 正偏差。两路通过不同步骤读取。

| 项目 | 面板 | 模拟万用表 | 显示值减测量值 | 默认限值 |
| --- | --- | --- | --- | --- |
| 电压 | 5.012 V | 4.975 V | +37 mV | ±50 mV |
| 电流 | 0.500 A | 0.500 A | 0 A | ±10 mA |

把规格「电压显示误差」收紧到 −0.020 至 +0.020 V，重新发布。默认包返回 0，新包超限返回 1。把负载改为 0.6 A 会使电流偏差变成 −0.1 A。电源和负载均有独立的关断及回读。面板应用设定后自动清空输入框，下一次输入前必须先完成上一次应用。

运行目录下的 `reports/A/result.json` 和 `report.html` 是引擎交付，示例另生成含读数区图像的 `summary.html`。原始 PNG 由同一运行的截图步骤登记为必需附件。Studio 运行历史校验来源、安装摘要、上游设定、调用、截图身份和内容。面板异常退出、未确认的输入或截图损坏时，不能以完整通过交付。截图仅限读数区或其中的电压、电流显示。无法写入任意控件、附加已有进程或访问其他应用。

## 本机显式启用

从仓库根目录构建。以下命令与普通 Windows 发布复用编译目录，三个宿主按需选择安装。安装源和许可证由部署者提供并审核。本机安装目录须由受信人员维护，摘要用于核对文件一致性。

```powershell
dotnet publish src/Ate.Studio -c Release -r win-x64 --self-contained false
dotnet publish src/Ate.Runner -c Release --self-contained false
dotnet publish src/Ate.Runner.Headless -c Release -r win-x64 --self-contained false
dotnet publish src/Ate.PanelSimulator -c Release -r win-x64 --self-contained false
dotnet build src/Ate.GuiAutomation.Studio -c Release
python3 tools/deploy.py pack --version 1.0 --output '<archives>'
python3 tools/deploy.py pack --app Ate.Runner.Headless --rid win-x64 --version 1.0 --output '<archives>'
```

分别打包匹配当前宿主的组件，指定尚未创建的组件目录。下例将启用面板的安装与普通安装分开。把 `<license>` 换成实际发行许可证文件。

```powershell
$plugin = 'build/managed/bin/Ate.GuiAutomation.Studio/release'
$publish = 'build/managed/publish'
$panel = "$publish/Ate.PanelSimulator/release_win-x64"
foreach ($app in @('Ate.Studio', 'Ate.Runner', 'Ate.Runner.Headless')) {
    $config = if ($app -eq 'Ate.Runner') { 'release' } else { 'release_win-x64' }
    $editor = if ($app -eq 'Ate.Studio') { @('--editor', $plugin) } else { @() }
    python3 tools/deploy.py stage-gui --app $app --version 1.0 --host "$publish/$app/$config" --runtime $plugin @editor --license '<license>' --output "<components>/$app"
    python3 tools/deploy.py install "<archives>/$app-win-x64.zip" "<install>/$app" --gui-automation "<components>/$app" --enable-panel-simulator $panel
    python3 tools/deploy.py locate "<install>/$app"
}
```

使用 `locate` 返回的宿主可执行文件。安装版 Studio 的 `--inspect-panel Read` 打开一次预览，列出已确认的数值控件后退出。只安装 GUI 组件时，独立 GUI 目标仍使用原有授权与台账。省略 `--enable-panel-simulator` 重新安装可切回禁用版本，正在运行的进程需要退出并从新版本重启。工程和运行包不能授予本机权限。

## 边界与软件验收

仅支持 `ATE.NET/Visual/4`、面板协议 1、主序列单次启动。物理设备、供应商驱动、总线时序、真实负载保护、远程控制和其他平台未验收。读写受超时限制，操作结果不明时禁止重发。随机管道由启动器和面板按当前用户及操作系统进程身份双向核验。先绑定 Windows 作业对象，再开放面板连接。进程异常退出后由系统回收子进程。

完成上面的构建后可运行本机验收。测试会短暂打开配套窗口，使用专用临时安装目录，覆盖缺组件、未启用、安装文件被替换、真实控件拾取与手势拦截、取消、目标及宿主退出、证据损坏、两种 Runner 正常和超限。验收生成的日志、运行包和截图不随仓库保存。

```powershell
dotnet build tests/Ate.Checks
dotnet run --project tests/Ate.Checks --no-build -- --panel-desktop
python3 tools/validation/check-panel.py --checks build/managed/bin/Ate.Checks/debug/Ate.Checks.exe
```

Windows x64 软件验收通过。使用临时安装的 Studio 打开编辑过的示例两次，确认未覆盖文件或自动执行。使用同一编辑器代码和独立 Win32 面板验证实际拾取、可见候选、取消、过期响应、单步、撤销与重做、导出 HTML 及多张截图回看。另在 1080 × 640 逻辑尺寸运行紧凑布局检查。桌面与无界面 Runner 各验证一份合格和一份超限报告，电压偏差均为 +37 mV，两种判定都保留截图以及电源、负载、面板的三条清理回执。

部署回归可用 `dotnet run --project tests/Ate.Checks --no-build -- --deployment --win32` 复现。默认以同一编译产物的两个版本标识验证安装、切换与回退，三个阶段各核验旧格式运行包的四份工位结果。恢复已有批次后先核对并换件，再加载下一包。安装新版本时如 Windows 暂时占用目录，只对原子重命名进行有限次重试。持续拒绝时原版本仍然可用。此项未对照两个不同源码版本的二进制。
