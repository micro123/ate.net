# ATE.NET Studio 使用指南

打开 `Ate.Studio.exe` 进入 **ATE.NET Studio | 测试工程开发**。这是可视化工程的工作区。第一次使用可以直接载入负载扫描示例，无需连接仪器。在主窗口按 **F1** 可打开内置的「使用引导」。

| 手上的文件 | 从哪里打开 |
| --- | --- |
| 标准 PDF、规格书 | 在空白页点「新建并启动 MCP」，连接后把原件交给独立 Agent。已有审核记录点「继续工作流」 |
| 可视化工程 `.atevis` | Studio 的「文件 → 打开工程…」，快捷键 **Ctrl+O** |
| 独立运行包 `.atepkg` | Runner 的「打开运行包」 |
| 模拟电源配置 `.atebench` | 「视图 → 设备与通信… → 打开配置…」，参见[电源驱动与通信调试](voltage-source.md#在-studio-中调试) |
| `music.net` GUI 测试计划 `.testplan.json` | [启动 Studio 的 GUI 测试演示](#musicnet-gui-测试演示) |

脚本工程从主窗口的「脚本工具」进入，详见[脚本教程](scripting.md)。从源码启动前，先按[构建说明](../README.md#构建与部署)准备 .NET SDK 和 SimpleSharp 原生库。在仓库根目录执行 `dotnet run --project src/Ate.Studio -c Release` 可启动主窗口。

## 从标准起草测试流程

无需先创建工程或载入示例。空白页点 **新建并启动 MCP**，待面板就绪后，让本机客户端连接 `http://127.0.0.1:7463/mcp`，再交给它标准文档和要处理的章节。开发模式不要求令牌，启动期间本机其他进程也可访问当前工作流。点「停止 MCP」即可关闭，已保存的审核记录仍可继续。也可以在「文件」菜单打开「测试工作流」，选择模板、手工录入或使用高级连接。

在「测试要求」核对来源、摘录、方法与限值，在「测试流程」逐条编辑、确认或拒绝。循环行标出次数和子步骤范围，沿同一条竖线连接的步骤是同级。点击步骤行可以修改参数。生成申请按工程列出包含的流程。在「覆盖与生成」可从每个工程的映射行返回对应流程。接受预览后仍需单独选择打开或导出。详见[工作流说明](workflow-tools.md)。

## 查找开发工具

| 目标 | 主窗口「视图」菜单中的入口 |
| --- | --- |
| 查找下一步操作 | 「使用引导」或 **F1**，点击任意步骤进入对应页面。再次按 **F1** 可返回引导 |
| 管理本机共享 | 「Agent 协作」中可选当前工程的权限，或启动一个独立的标准工作流 |
| 配置工位和通道 | 「工位与仪器」中选设备，核对已分配资源的工位数，再应用接线 |
| 调试连接或驱动 | 「设备与通信」与「驱动开发」分别打开独立窗口，左侧为配置，右侧为脚本和调试记录 |
| 检查扩展 | 「设备扩展管理」中查看组件、授权和当前工程依赖 |

关闭窗口时，如果工程有未保存修改，可选择保存后退出、放弃修改或取消。按 **Esc** 可保留当前编辑。脚本工作区有独立的[视图和停靠面板](scripting.md#视图与台架导航)。

## 第一次运行负载扫描

1. 点击工具栏「载入示例」。在左侧「工程资源管理器」点「测试序列」，在中间双击「负载扫描」展开子步骤。
2. 选中「输出电压」，在右侧「属性」查看输入、单位及判定限值。示例从「读取电压」取值，合格范围为 **4.95–5.05 V**。
3. 按 **F6** 检查工程，然后点「仿真」或按 **F5**。
4. 在底部「运行输出」按工位和类型筛选。也可以进「数值监视」，选 **D 工位**，再点「输出电压」。该工位在 **0.5 A** 的第二个扫描点读到 **4.92 V**，低于下限 **0.03 V**。这是示例预设的超限，用来练习定位异常。

## 编辑可视化步骤

先用 **Ctrl+Shift+S** 将示例另存为一个练习工程。以修改「输出电压」判定为例，在右侧「判定限值」把下限从 `4.95` 改为 `4.90`，点击「应用参数」。按 **Ctrl+S** 保存，再检查和仿真。在「数值监视」查看第二个扫描点，该点的 4.92 V 现在落在合格范围内。

| 要做的事 | 在「测试序列」里的操作 |
| --- | --- |
| 添加步骤 | 从「节点工具箱」拖到序列中的目标位置。点击工具箱中的节点也可插入步骤 |
| 添加子步骤 | 选中扫描或条件等容器，再从工具箱添加 |
| 修改名称、输入或判据 | 选中步骤，在右侧「属性」修改并点「应用参数」。只改名称可按 **F2** |
| 上移或下移 | 在序列行上点右键，选择「上移一步」或「下移一步」，也可用 **Ctrl+↑ / Ctrl+↓** |
| 临时停用 | 选中步骤，按 **Ctrl+D** 切换启用状态 |
| 删除或撤销 | 右键选「删除所选及子步骤」。如果还有步骤引用它的输出，先改好引用。用「编辑 → 撤销」撤回更改 |

## 从设备目录添加角色

1. 打开「设备角色」。已有角色时，在左侧选「设备目录」。输入设备名、操作名或接口标识，例如 `thermometer`，也可以按模拟传输方式筛选。
2. 在「温度采集」这一行点「配置角色」。选择驱动，在右侧指定角色标识、连接和超时。此时尚未改动工程，可点「返回设备目录」重新选择。
3. 点「添加角色」后返回「测试序列」，从节点工具箱添加「读取温度」。工位使用的实际映射在「工位与仪器」中配置。

目录只列出当前可用的模拟接口。系列设备的操作摘要按默认型号展示，选定具体型号后以配置页列出的可用方法为准。找不到已安装的驱动时，核对「管理设备扩展」中的启用状态和 Studio 授权。

## 调试、回看和发布

| 操作 | 快捷键 |
| --- | --- |
| 检查工程 | **F6** |
| 仿真或继续 | **F5** |
| 暂停或继续 | **F8** |
| 切换断点 / 编辑断点条件 | **F9** / **Ctrl+F9** |
| 步入 / 步过 / 步出 | **F11** / **F10** / **Shift+F11** |
| 停止 | **Shift+F5** |
| 保存 / 另存为 | **Ctrl+S** / **Ctrl+Shift+S** |
| 发布运行包 | **Ctrl+Shift+B** |

- **跟踪执行。** 点行首圆圈切换断点。按 F11 从第一步开始，调试时用「当前行」返回箭头所在行。右侧只显示调用栈、变量与最近值、断点摘要。勾选变量后可选「仅监视」。步骤参数只读，暂停时可单独编辑条件断点。详见[负载扫描调试示例](test-engineer-manual.md#15-在第-2-个负载点暂停)。
- **定位异常。** 在「运行输出」按 **Ctrl+F** 搜索，或者用「仅异常」筛选。双击日志可跳到对应步骤。
- **回看一批的结果。** 在「运行历史」选择 Studio 或 Runner，按工程、序列号或批次查询。选中运行后，可「查看过程记录」或对已校验的记录点「回放测量数据」。参见[数值监视和回放](monitoring.md)。
- **交给 Runner。** 保存工程后点「发布运行包」。运行包写入 Studio 数据目录下的 `visual/packages`，发布成功时状态栏显示文件名。在 Runner 点「打开运行包」选择生成的 `.atepkg`，按当前工位配置录入序列号、确认并启动。再次修改工程后，需重新发布才能交付新版本。

## 仪器和界面联测

在「产品模板」选择「联合仿真 · 直流监视器与万用表」。点第二步「等待控件可见」，在右侧选择目标，或点「拾取控件」实际点选。F11 步入，F5 继续，结束后在「报告」查看数值和截图。拾取和执行需要本机 Windows 配套组件。参见[试用与安装](panel-simulation.md)和[标准仪器、波形与帧协议](standard-instruments.md)。

## music.net GUI 测试演示

通过 `--music-gui-demo` 打开「music.net · 演示曲库搜索」，可以在步骤行拾取目标控件、撤销、另存计划、执行草稿和查看截图。直接打开 `.testplan.json` 仍是只读预览。Studio 主窗口的「测试序列」编辑器用于 `.atevis` 工程。

### 打开和运行

以下命令用于 Windows 桌面，假定 `ate.net`、`music.net` 和 `GuiNet` 仓库相邻，且已准备各项目所需的构建依赖。在 `ate.net` 仓库根目录执行。已准备好三个程序产物时，可直接执行最后的启动命令。

```powershell
dotnet build ../music.net/src/Music.Desktop/Music.Desktop.csproj -c Debug -p:MusicGuiAutomation=true
dotnet build tests/Ate.Checks/Ate.Checks.csproj -c Debug
dotnet build src/Ate.Studio/Ate.Studio.csproj -c Release

& .\build\managed\bin\Ate.Studio\release\Ate.Studio.exe --music-gui-demo `
  .\tests\Ate.Checks\Fixtures\Gui\MusicSearch\music-search.testplan.json `
  ..\music.net\src\Music.Desktop\bin\Debug\net10.0\Music.Desktop.dll `
  .\build\managed\bin\Ate.Checks\debug\Ate.Checks.dll
```

在用例窗口点击「运行 GUI 测试」。播放器会打开独立的演示曲库，搜索 `Midnight walking`，核对结果页标题和 **4 首**的结果摘要。通过后播放器将结果保留 15 秒并关闭。Studio 显示「通过」后，点击「打开结果截图」。截图输出为本仓库的 `build/validation/music-search-window.png`。

### 拾取控件

1. 在「输入搜索词」行点「拾取元素」。Studio 会启动一个带独立演示数据的播放器。等窗口出现蓝框，再把鼠标移到顶部的搜索框。高亮跟随当前命中的可定位控件。
2. 点击搜索框，等待播放器退出。该行的 `locator` 应显示 `music.search.query`。在「提交搜索」行重复，点放大镜应得到 `music.search.submit`。拾取不会执行搜索。按 Esc 或等待 30 秒可取消，已按下的鼠标需松开。
3. 也可以点该行的「控件树」，从下拉列表选择控件，再点「应用到当前步骤」。列表仅包含能按类型和稳定 ID 或名称唯一定位的可见控件。目标未声明 Pick 时自动走此路径。列表来自本次预览，运行时会重新定位。
4. 选错时点「撤销拾取」。点「运行 GUI 测试」会使用当前草稿。要保留修改，关闭前点「另存计划…」，使用新的 `.testplan.json` 文件名。重开时将上面命令里的测试计划路径换成副本路径。

目前每次拾取都从演示曲库初始页开始，仅支持修改主序列中已有固定定位器的直接子步骤。搜索词、断言值、步骤增删和排序仍在 JSON 中编辑。

### 修改 GUI 步骤后复跑

1. 打开 [music-search.testplan.json](../tests/Ate.Checks/Fixtures/Gui/MusicSearch/music-search.testplan.json)。在 `Configuration` 里编辑 `query`、`expectedTitle` 和 `expectedSummary`。更换搜索词时，也要按演示曲库的预期结果更新两项断言。
2. 在 `Main.Children` 中编辑测试步骤。数组顺序决定执行顺序，`TypeId` 指定操作，`Arguments` 保存控件定位、输入和断言参数。`Setup.Children` 连接播放器，`Cleanup.Children` 清理自动化输入。
3. 保存 JSON，关闭之前的演示窗口，再运行上面的 Studio 启动命令，使窗口读入修改后的计划。点击「运行 GUI 测试」，检查状态和截图。

## 复验两个工作区的界面

按照[构建说明](../README.md#构建与部署)准备匹配的原生库，在仓库根目录运行以下命令。需要查看界面截图时，在检查命令末尾加 `--capture`，输出写入已忽略的 `build/validation/`。

```powershell
dotnet build Ate.slnx -c Release -m:4
$checks = "build/managed/bin/Ate.Checks/release/Ate.Checks.dll"
$adapter = "build/managed/bin/Ate.Studio.Mcp/release/Ate.Studio.Mcp.dll"
dotnet $checks --studio-views
dotnet $checks --workflow $adapter
dotnet $checks --workflow $adapter --software
dotnet $checks --workflow $adapter --software --win32
```

工作流检查加 `--software` 会禁用 GPU，核对实际渲染器为 `Software`、图形 API 为 `None`，再从画面像素检查两张要求卡片和测试步骤表的 12 处圆角是否连通。默认使用离屏窗口，Windows 上加 `--win32` 可复验真实窗口。Windows x64 的 CPU 光栅化在离屏 100% 和 Win32 GDI 150% 缩放下均已通过。分别将环境变量 `SIMPLESHARP_SOFTWARE_THREADS` 设为 `1` 和 `8` 后复验，同一后端的两张检查画面在两种线程上限下逐像素一致。

Windows 离屏检查已通过，覆盖 F1 引导、退出前保存、脚本台架接线、阶段折叠和定位、嵌套循环以及从工程预览返回流程。紧凑布局检查包含 800 × 480 和 1024 × 600。检查使用临时仿真数据，未接入真实仪器。原始截图与日志不随仓库保存。[本机 MCP 检查](studio-mcp-http.md#构建与复验)另行验证端口冲突、重试与停止。

## 深入使用

- [台架、工位和仪器接线](dynamic-stations.md)
- [储能变流器工作区](pcs-guide.md)
- [远程 Runner 调试](remote-implementation.md)
