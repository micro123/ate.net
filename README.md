# ATE.NET

[Visual/8 扩展指南](docs/extension-roadmap.md)涵盖方法库、流程入口、结构化参数、分段仪表仿真、领域工作区和结果交付。

[Visual/9 组合设备实操](docs/composite-devices.md)介绍如何定义设备需求，为同一台模拟仪器配置直流源、交流源、电子负载和监测角色，核对并用、交接和整机功率，再用[双工位接线](examples/stations/composite-2.atestations)运行。

在 Studio 的「产品模板 → 温度与电压 · 分时采集」打开[双工位分时示例](docs/extension-roadmap.md#双工位分时示例)，配合[接线配置](examples/stations/sensors-2.atestations)试用共用温度探头和双通道万用表。

自定义虚拟串口设备可参考[申请分时并核准交接](docs/custom-devices.md#申请分时并核准交接)，用可调量程采集盒验证按测试项恢复配置和回读。

在「产品模板 → 上电与关断 · 设备占用块」打开[分段输出示例](docs/extension-roadmap.md#设备占用块与跨批次会话)，使用[两站共用接线](examples/stations/output-blocks-2.atestations)验证自动关断、测量和提前交接。Studio 可单独授权 [MCP 查看资源与提议占用范围](docs/studio-mcp-workflow.md#测试程序的资源与占用块)。

手上只有标准文档时，在空白 Studio 中点 **新建并启动 MCP**，或在工具栏点 **启动 MCP**。两者都会新建空白测试工作流，在固定地址 `http://127.0.0.1:7463/mcp` 启动本机开发服务。连接后再把标准交给 Agent。启动期间本机进程无需令牌就能访问当前工作流，用完请停止服务。已有工作流用 **继续工作流** 打开。详见[本机 HTTP 接入、Codex 配置和高级连接](docs/studio-mcp-http.md)。

[标准文档与多流程 MCP 工作流](docs/workflow-tools.md)介绍从「文件 → 测试工作流」启动独立客户端协作，逐条核对条款、编辑和审核流程，再生成可视化工程。附[温度计比对模板](examples/workflows/temperature-comparison.json)和[仿真练习文档](examples/workflows/temperature-spec.txt)。原件由独立客户端自行处理，Studio 通过 MCP 接收来源信息和条款草稿，不接入外部模型。

基于 SimpleSharp 的桌面自动测试软件。**Studio** 开发测试工程、设备驱动和测试项，**Runner** 装载发布包、执行测试并生成报告。两款程序分别部署，共享无界面的执行内核。常规样例使用模拟设备。储能变流器工程另支持文件回放和只读采集，现场设备尚未验收。

**面向测试开发工程师**　[ATE.NET 测试开发工程师用户手册](docs/test-engineer-manual.md)从一次可复现的负载扫描超限入手，覆盖可视化编排、规格管理、设备联测、多工位部署、远程调试和归档复核，并附验收矩阵与交接单。

[模拟设备工程上手](docs/device-projects.md)介绍如何在 Studio 调试 JavaScript 驱动、配置设备角色、搭建直流模块测试，再用同一运行包切换桌面和无界面 Runner 的模拟台架。可直接从「产品模板 → 直流模块 · 四设备负载扫描」开始。

[非标准设备上手](docs/custom-devices.md)介绍如何在「驱动开发」中用动作表定义设备、生成驱动、安装授权并在多工位测试中使用。附[指示灯检测盒](examples/devices/lamp.atedevice)和[FY3900 信号源](examples/devices/fy3900.atedevice)两份可导入的虚拟 UART 示例。

[FY3900 实机只读驱动](docs/custom-devices.md#fy3900-实机只读回查)可从命令行核对型号及双通道设定，兼容多余换行。导入的虚拟 UART 驱动继续用于仿真。桌面实测使用下文的通用仪器步骤。

[系列驱动和任意波实操](docs/driver-families.md)演示如何用一份驱动定义多种型号、专属命令和参数档位，按工位分配型号，导入 CSV、绘制周期并用示波器仿真核对。

[标准仪器与帧协议仿真](docs/standard-instruments.md)提供八仪器电阻与纹波联测、Modbus RTU/TCP、CAN 数据帧及自定义串行采集示例，涵盖结构化参数编辑、波形回放和故障验证。

[ZUS 示波器采集](docs/zus-scope.md)可从「视图 → 示波器采集」通过局域网只读查询、读取单路或双路波形、保存与回看 WFM，并按通道导出 CSV。

[双路信号直连工程](docs/fy3900-direct.md)用通用信号源和示波器步骤编排。Studio 从「文件 → 载入双路信号直连示例」进入，在「测试环境」选择模拟设备或本机仪器，也可只选满足条件的测试项。Studio 可单步调试，桌面 Runner 可独立配置后手动实测，两端共用工程视图。本机示例使用 FY3900 与 ZUS 兼容示波器，正常完成后恢复信号源初态。

[直流监视器与仪器联合仿真](docs/panel-simulation.md)把 GUI 操作和设备测量放进同一运行。Studio 的「产品模板 → 联合仿真 · 直流监视器与万用表」可离线编辑。拾取控件、查找可见候选和运行时需要在本机显式启用 Windows 模拟面板。

已准备好 Windows Release 产物时，在仓库根目录执行 `python3 tools/validation/check-panel.py --open-studio` 即可打开[本机联合仿真示例](docs/panel-simulation.md#本机快速试用)。按 F11 步入或 F5 运行。

**第一次使用 Studio？** 从 [Studio 使用指南](docs/studio-guide.md)开始。前半部分带你用负载扫描示例打开工程、修改步骤和仿真，后半部分介绍如何运行和修改 `music.net` GUI 测试。

**用 C# 开发测试过程和虚拟驱动**　从 Studio 的「文件 → 打开 C# 仿真工程」进入，或执行 `Ate.Studio.exe --managed`。按 F6 编译、F9 设断点、F5 调试、Ctrl+F5 试跑。设备 SDK 由 DC/1 台架生成。保存并发布后，把冻结的 `.atepkg` 交给独立 Runner 或 Headless。只运行可信工程和运行包。见 [C# 仿真工程、编辑器与交付](docs/managed-scripting.md)。

[四类虚拟产品快速上手](docs/virtual-products.md) · [双程序目标与验收计划](docs/product-goals.md) · [脚本教程](docs/scripting.md) · [开发计划](docs/roadmap.md) · [评审记录](docs/goal.md) · [Studio 视图](src/Ate.Studio/Views/VisualShell.gui) · [Runner 视图](src/Ate.Runner/Views/RunnerWindow.gui)

**从设备定义生成类型声明**　在 Studio 目录运行 `Ate.Studio.exe --device-sdk` 查看全部内置模板。运行 `Ate.Studio.exe --device-sdk scope <新目录>` 可获得示波器的 C# 接口、Python 和 TypeScript 声明、JavaScript 提示、契约说明及模板约束。详见 [SimpleSharp 组件接入与复验](docs/simplesharp-integration.md)。

## 可视化开发

[功能进度与待办](docs/studio-progress.md) · [动态工位与仪器接线](docs/dynamic-stations.md) · [数值监视与归档回放](docs/monitoring.md) · [储能变流器使用说明](docs/pcs-guide.md) · [PCS 验收记录](docs/pcs-progress.md)

### 组件、页面与历史

- **试用现成页面**　打开“产品模板”，选“PCS · 效率组件与功率趋势”，按 F5。点选 T34-02，查看 97.0970 kW 的直流均值和 192 秒处的 97.189 kW。此单项示例可以四工位运行，无需专用算法 DLL。
- **制作组件**　在负载扫描示例中右键“输出电压”，选“提取为组合节点”。或在“工程引用”点“新建工况组件”，设置功率记录条件、均值窗口、公式和判据后用仿真工况试算。导出的 `.atelib` 可在其他工程添加引用。
- **配置视图**　从实例属性“插入配套视图”，也可在“视图设计”拖入字段，先放工况表，再放直流功率趋势图。包作者可[把单输入模板设为默认组合](docs/data-view-acceptance.md#选择默认组合)。用右侧属性修改范围、选列或整组切换到另一个实例。检查绑定后保存并发布。
- **运行与复核**　Runner 只需冻结的 `.atepkg` 和运行时依赖。第二版可视化工程未配置页面时可从“公开结果”展开原始记录。Studio 在“运行历史”中可回放冻结页面。缺少所用分析模块时能查阅已校验的历史，执行前需要安装相符的模块。

详见[操作与验收](docs/data-view-acceptance.md)、[PCS 完整方案迁移](docs/data-view-acceptance.md#从-studio-启用与升级)和[组件设计](docs/pcs-component-design.md)。

### 工程与调试

想试用储能变流器工程，可打开“检测方案”，点“PCS · 效率与损耗仿真”后按 F5。选择“PCS · 完整检测方案”可编排 60 个项目，在“准备清单”查看缺口。完整检测方案的运行包只使用 A 工位，Runner 复算已保存记录。

启动 Studio 后，点“载入示例”打开负载扫描，或从“产品模板”选择模拟工程。若要自行搭建，选择对应型号的“空白工程”，在测试序列工具箱点“添加扫描”，选择通道或负载，逐项点击产品测项。每次会插入一对测量和判定步骤，可分别修改参数和限值。

双击序列容器行展开或折叠，F2 改名，Ctrl+D 禁用。可以将工具箱中的步骤拖入序列、流程图、数据流或积木。属性可点“应用参数”，切换步骤或保存时也会提交有效修改。Ctrl+Shift+S 另存。切换工程时自动保存。「文件 → 关闭工程」或 Ctrl+W 保留主窗口，关闭工程或退出时有修改会提示保存、放弃或取消。异常退出后可从文件菜单恢复已提交的修改。

选择工位后点“仿真”。在运行输出中按 Ctrl+F 搜索，结合来源和类型筛选。双击记录定位步骤，Ctrl+C 复制当前行，Ctrl+Shift+C 复制筛选结果，Ctrl+E 导出筛选结果。需要脚本时打开“脚本工具”或使用 `--scripts`。

在负载扫描示例中切到 D 工位，打开“数值监视”并按 F5。点“仅异常”，选择“输出电压”，可看到 4.92 V 低于下限 0.03 V。在“运行历史”查询 Studio 或 Runner 的记录，选中一条后点“回放测量数据”，可从异常点追溯到对应的执行记录。

按 F1 查看使用引导，F6 检查工程，F5 仿真或继续，F8 暂停，F9 切换断点，Ctrl+F9 编辑条件，F11 步入，F10 步过，Shift+F11 步出，Shift+F5 停止。详见[可视化调试示例](docs/test-engineer-manual.md#15-在第-2-个负载点暂停)。检查和发布在后台执行，含采集记录时状态栏显示核验进度。可点“停止”取消，已保存的工程仍会保留。Ctrl+Alt+T 切换蓝色和青绿主题。工程文件页可一次加入多个工程，切换前保存当前工程，回到原文件后保留本次会话的撤销记录。

规格库支持批量编辑和 Excel 工作簿交换。先导出一份样表，在“规格”工作表中按测试项、型号、单位、下限、上限五列填写，型号留空表示通用规格。导入时使用常量数值，查看新增、修改和删除后再应用整表。仪器、规格、操作台和报告等专用表单离开前需要点应用。

工程保存在 Studio 数据目录的 `visual/*.atevis`，发布包位于 `visual/packages`。在 Runner 打开运行包，按提示扫码、确认并执行。可视化模板默认在 D 工位模拟偏差。详见[可视化开发与验证](docs/visual-studio.md)。

### 同一程序在多个工位上运行

1. 在 Studio 的“视图 → 工位与仪器”或 Runner 的“工位与仪器”设置工位、扫码顺序和最大并发数。选择“独立启动”可逐件确认、取消、签收和换件。选择“整批启动”可一次启动全组。
2. 选中程序中的仪器或采集节点。共享一台表用“整机分时”，设备支持独立并发采集时用“独立通道”。填写实际资源名、路数和各工位通道。
3. 先点“导出配置”保存独立的 `.atestations` 文件，再点“应用配置”。Runner 可打开同一配置，也可以用启动参数指定。本机接线与运行包分开保存。旧包不指定配置时仍使用原工位。

要试用同一程序的两种部署方式，在 Studio 载入负载扫描示例并发布。Runner 打开同一包，分别导入[双工位整批](examples/stations/load-sweep-2.atestations)和[八工位独立](examples/stations/load-sweep-8.atestations)配置。[详细说明](docs/dynamic-stations.md)包含多台仪器的接线、无界面使用和归档校验。当前使用模拟设备。

### 从 Studio 下载到另一台 Runner 并调试

1. 在受控局域网内，点 Runner 标题栏的“远程调试”，选本机网卡和端口并开启。无界面版可执行 `Ate.Runner.Headless --remote-debug <本机IPv4> 48020 --service <数据目录>`。默认不监听，连接为明文，无身份认证。
2. 在 Studio 点“目标”或“调试 → 管理远程目标”。在“连接”页选网卡并点“查找”，核对发现的设备，或手填地址和端口，再点“连接”。
3. 在“程序与工位”点“检查并生成”或“选择运行包”，再点“下载到 Runner”。下载只添加候选包。现场常规任务可继续运行。
4. 等 Runner 整台空闲后，选择与当前可视化工程匹配的候选包和一个工位，点“调试”。可用 F11 步入、F10 步过、Shift+F11 步出、F5 继续，在“现场监视”和“结果回放”查看数据。远程切换常规版本还需要 Runner 本机单独授权。

[操作与验收说明](docs/remote-implementation.md)包含停点接回、版本回退、权限和跨平台验证范围。首次联调可用负载扫描示例，默认工位 D 会模拟电压超限。

## 四类产品快速体验

将独立发布的 Runner 和示例压缩包分别解压，在 Runner 打开示例包内 packages 目录的 .atepkg。选择 Converter、Temperature、DigitalIO 或 Amplifier，按[模拟件编号表](docs/virtual-products.md#用-runner-运行一批)录入合格、超限或异常件并逐项确认。项目源码与四种模型参数放在示例包的 projects 目录，Studio 可直接打开。示例包与两个应用均可按下文重新生成。

Runner 测试结束后，顶部按工件统计，右侧优先显示异常原因和超限读数。点「只看问题」筛选，点左侧工位或在表格中按 Enter 查看该件全部读数。查看单个工位不会改变整批签收的范围。参见[操作台复核示例](docs/virtual-products.md#在操作台复核这一批)。

## VirtualLab 快速体验

1. 启动 `Ate.Studio.exe --lab`，首次会创建 VirtualLab。切换到 driver.js，选择右侧断点行 5，点“调试”。点“继续”可以在卸载时再次暂停。在“台架与测试项”点“编辑设备接线”修改设备角色对应的驱动、通道与资源，点“应用接线”写入草稿。退出前请保存。
2. 在 Studio 点“保存 → 发布 → 导出运行包”，选择新的 `.atepkg` 文件。文件含冻结的脚本源码和台架。导出不覆盖现有文件。旧工程仍可从同一工程目录打开。
3. 仅将 Runner 发布目录和运行包交给操作端。启动 `Ate.Runner.exe` 后点“打开运行包”，或将文件路径作为启动参数传入。装载不会运行脚本。使用默认配置时，输入四个不同的序列号后点“启动四工位”。VirtualLab 默认 A 至 C 合格，D 电压和纹波超限。可打开报告目录，再点“下一批”。
4. Runner 使用独立的用户数据目录 `<local-app-data>/Ate.Net/Runner/Simulation`。Studio 的工程与调试记录仍在 `<local-app-data>/Ate.Net/Simulation`。将占位符替换为当前用户的本地应用数据目录。

运行包是带格式版本、工程版本和 SHA-256 校验的 UTF-8 JSON。校验可发现意外损坏，不提供发布者身份认证或保密。请只运行可信来源的包，脚本子进程具有当前用户的权限。

## 构建与部署

使用支持 net10.0 的 .NET SDK 和 .NET 10 运行时。开发期默认与 GuiNet 源码仓库并列，可用 MSBuild 属性或环境变量 `SimpleSharpRoot` 指向 SimpleSharp 仓库根。Studio 需要包含 `DockLayout.ShowFloatingTitleBar` 的配套 SimpleSharp 源码，见[独立窗口与浮窗](docs/studio-progress.md#独立窗口与浮窗)。更新 GuiNet 后请同步构建原生库，旧库缺少 X11 标题栏动作和 Wayland 尺寸还原修复。操作台与验收程序共用本项目的 `build/managed` 输出布局。

Linux 开发时将环境变量 `SIMPLESHARP_NATIVE_DIR` 设为包含 `libsimple_sharp_native.so` 的目录。构建后可运行 `dotnet run --project tests/Ate.Checks --no-build -- --desktop --capture` 检查主窗口、浮窗、模拟面板和[测试计划工作台](docs/studio-guide.md#复验测试计划工作台)，离屏图像保存在 `build/validation/`。桌面动作验收见[开发进度](docs/studio-progress.md#应用标题栏与图标)。

Windows 先按 GuiNet 说明准备匹配的 Release 原生库和依赖，默认取自其 `build/windows/Release`，可设置 `SimpleSharpNativeDir`。

在本仓库根执行以下命令。

```powershell
dotnet build tests/Ate.Checks/Ate.Checks.csproj -c Release
dotnet run --project tests/Ate.Checks -c Release --no-build -- --stations
dotnet publish src/Ate.Runner -c Release -r win-x64 --self-contained false -o build/managed/publish/Ate.Runner/release
dotnet publish src/Ate.Studio -c Release -r win-x64 --self-contained false
dotnet run --project tests/Ate.Checks -c Release --no-build -- --products --published --win32 --sample
```

Studio 和桌面 Runner 包含本机仪器适配，指定 `win-x64` 只发布对应平台的实现。无界面 Runner 保留仿真执行。两个独立输出目录分别是 `build/managed/publish/Ate.Studio/release_win-x64` 和 `build/managed/publish/Ate.Runner/release`。请分发对应程序的完整运行文件，包括原生 DLL、依赖、运行时配置和许可证。部署机需要匹配的 .NET 10 x64 运行时，无需 SDK、Node.js、工程源码目录或另一款程序。运行包中包含执行所需的 JavaScript。验证命令可在 `build/validation/VirtualLab-v1.atepkg` 留下示例包。

在 Studio 的脚本工作区按 Ctrl+Alt+E 检查并授权[本地仿真插件](docs/scripting.md#仿真插件)。运行包包含插件和依赖的冻结版本。要另选工作区，可按顺序指定 `Ate.Studio.exe --data-root <studio-data> --runner-data <runner-data> --scripts` 和 `Ate.Runner.exe --data-root <runner-data> [运行包]`。尖括号替换为相互独立的数据目录，中括号表示可选。Studio 的第二个选项指定历史页中 Runner 的查询目录，不会重新启动测试。未指定的选项使用相应的默认目录。

### 独立分发和回退

发布后可用 Python 3.10 或更新版本执行下列命令。打包、版本切换和独立验收脚本使用 Python。直接在两台机器各解压一款软件时只需对应运行时。默认压缩包位于 `build/managed/publish/`，内有 `ate-release.json`，列出依赖、运行时、默认数据位置、文件长度和 SHA-256。支持本机实测的桌面包在清单中以 `manualInstrumentTests` 列出接口，并标记 `simulationOnly` 为 `false`。打开工程和装载运行包后默认仿真，桌面用户需单独配置和启动实机测试。只分发核对过来源的压缩包。不要把用户数据放入安装目录。

~~~powershell
python3 tools/deploy.py pack --version (git rev-parse --short HEAD) --check-revision
python3 tools/deploy.py install build/managed/publish/Ate.Studio-win-x64.zip ./build/validation/studio-home
python3 tools/deploy.py install build/managed/publish/Ate.Runner-win-x64.zip ./build/validation/runner-home
$runner = python3 tools/deploy.py locate ./build/validation/runner-home
& $runner
~~~

以 Git 提交号作为版本时，`--check-revision` 会在写入两个 ZIP 前核对应用和托管依赖的 Windows 产品版本。正式交付前先提交宿主源码，再构建和发布。若本地验收包含未提交改动，使用 `--version "$(git rev-parse --short HEAD)-local" --check-revision`。此时提交号只标识构建基线，以实际 ZIP 的 SHA-256 区分各次产物。使用其他自定义版本标签时省略此选项。

需要缩短 Studio 首次编译 C# 的等待时间时，可在带目标 RID 的 Studio 发布命令后加 `-p:SimpleSharpPrecompileRoslyn=true`。这会使用 ReadyToRun 预编译两个 Roslyn 程序集，需要相应的运行时包和交叉编译工具，分发包会增大。默认关闭。Runner 不需要这些编译器程序集。实测与复现命令见[组件复验](docs/simplesharp-integration.md)。

默认发布目录被占用时，可复用原编译输出，把 `dotnet publish` 的输出单独放在 `<publish-root>/Ate.Studio/release_win-x64` 与 `<publish-root>/Ate.Runner/release`。用 `pack --publish-root <publish-root> --output <zip-directory>` 分别指定发布文件和压缩包根目录，替换尖括号中的占位符。运行带 `--published` 的专项测试时，将环境变量 `ATE_RUNNER_EXE` 设为该目录下 Runner 可执行文件的完整路径。部署复验可传 `--deployment --win32 --distribution=<zip-directory> --previous=<previous-zips> --legacy=<old-run-package>`，后两项分别指定旧版归档目录和对应旧版运行包。

首次安装使用空目录，后续安装同一产品时复用该目录。工具在切换前校验全部文件并更新 active.json。使用 locate 给出的可执行文件启动，在下次启动时生效。安装另一版本后可用 `python3 tools/deploy.py rollback ./build/validation/runner-home` 切回上一版，再次 locate。Studio 用其自己的目录。该流程不改变运行包、已启动的进程和用户数据。回退应用前应保留匹配的工程和运行包，旧应用不保证支持新增字段。

### 发布可视化工程与安装可选扩展

Studio 可以从已保存的工程直接生成带版本的冻结运行包。将 `<project>`、`<package-directory>` 换成现有可视化工程文件和发布目录。将第一行的安装目录换成实际位置。输出为新包的完整路径。发布失败返回 2，不会自动运行或安装任何扩展。

~~~powershell
$studio = python3 tools/deploy.py locate ./build/validation/studio-home
& $studio --publish-visual "<project>.atevis" "<package-directory>" | Out-Host
~~~

声明式电压检查、效率与页面不需要算法扩展。对于[包含托管算法的工程](docs/data-view-acceptance.md#独立托管扩展)，先核对可信的预编译实现。将 `<trusted-extensions>` 换成只含所需配对 `.ateext` 和 `.dll` 的目录，分别为需要它们的两款程序安装。例如给 Runner 增加扩展时执行下列命令。

~~~powershell
python3 tools/deploy.py install build/managed/publish/Ate.Runner-win-x64.zip ./build/validation/runner-home --extensions "<trusted-extensions>"
~~~

每次指定完整的扩展集合。扩展和应用共同决定本机安装版本，`locate` 和 `rollback` 会重新核对。省略 `--extensions` 即安装普通版。切勿手改版本目录。直接解压部署时，将同一套可信文件放入应用程序旁的 `extensions/`。扩展使用宿主进程的权限，文件摘要不证明可信来源。旧记录无需扩展即可查看。

### 命令行执行

Runner 还支持显式命令行执行。将示例中的相对路径替换为运行包和输出目录。退出码 0 表示全部合格，1 表示测试完成但有超限，2 表示参数、装载或执行异常，3 表示返回记录未完成或需复核。

```powershell
./Ate.Runner.exe --run ./VirtualLab-v1.atepkg ./results SN01 SN02 SN03 SN04
$LASTEXITCODE
```

使用本机配置时将 `--stations <配置文件>` 放在最前。独立启动的单次执行还需在输出目录后指定 `--station <工位名> <编号>`。需要确认或签收时，请使用窗口或[本机标准输入会话](docs/dynamic-stations.md#无界面操作)。

## Studio 工作区

拖动文档与工具窗口可拆分、浮动和重新停靠。点图钉切换自动隐藏。用“视图”找回关闭的工具窗口，或保存、重置布局。退出时会保存布局。工程树可打开入口、模块和资源，按 Ctrl+Shift+N [管理模块](docs/scripting.md#公共模块和工程资源)。Ctrl+Alt+X 打开随当前文件变化的工具箱，F4 查看文件属性。Ctrl+S 保存全部，Ctrl+W 关闭当前文档。未保存时可以取消关闭，外部编辑导致保存冲突时保留内存中的草稿。

Ctrl+F 查找、Ctrl+H 替换、F3 继续查找。可切换当前文件和整个工程，区分大小写，按字面匹配。跨文件全部替换可用工具栏撤销。Ctrl+Space 补全，点击行号或按 F9 切换断点，点“定位源码”定位检查结果。

在“序列与产品规格”中，双击分组可收展子项。分组名用斜杠分层，如 `main/电压/空载`，最多四层。拖至目标行的上、下沿可前后排序，拖到分组中央可移入。Ctrl 或 Shift 多选，选中分组会包含全部子项。批量应用时空白保留原值，右键可启用、禁用、删除或撤销。仿真中的绿色箭头指示最近开始的 `recipe()` 步骤。自编脚本可以按组运行 `yield* recipe("main")`，包含其子组。序列和脚本共用工程保存。

按 Ctrl+Alt+R 载入本机仿真记录后，可查看[信号、质量和报告](docs/scripting.md#历史与信号分析)。按 Ctrl+Alt+O [设计 Runner 操作台](docs/scripting.md#操作台设计与换件)。可选跨批排重、准备步骤和结果签收。需要确认或签收的包请使用窗口或 [Runner 本机会话](docs/scripting.md#本机标准输入会话)。

## 兼容操作台

以下为已有 TCP/SCPI 模拟操作台及历史查看功能。开发端通过 `Ate.Studio.exe --console` 进入。旧版 `--operator` 和 `--project=工程名` 也继续可用。独立部署请使用 Runner。

```powershell
dotnet run --project src/Ate.Studio -c Release -- --console
dotnet run --project src/Ate.Studio -c Release -- --console --fullscreen
```

窗口版按当前桌面缩放请求 1920×1080 物理像素的客户区，工作区不足时预留窗口边框。全屏模式跟随显示器。可用宽度达到 1260、高度达到 700 逻辑单位时，工位表右侧在运行前显示生效程序和通道，运行后可以点按 A 至 D 查看波形和逐项判定。复核页同时显示波形、规格、耗时和诊断。较小窗口点“逐项判定”与“查看波形”切换。

1. 确认顶部“仅仿真”标记。点按 A 至 D 行的序列号，使用屏幕键盘输入并确认。允许保留默认编号，拒绝空号、超长和同批重复号。
2. 左下角选择仿真情形，按钮文字表示当前模式。点“开始测试”冻结四个编号。A、B 共用一台仪表，C、D 各自独立。可点“取消测试”，等清理完成后再启动。
3. 默认程序 `rms-STD` v1 采集每路 256 点，采样间隔 100 μs，按 RMS ≤ 2.500 V 判定。正常模式预期三项合格、D 超限。断线模式预期 A、B 合格，C 异常且没有读数，D 超限。
4. 点“结果复核”优先查看超限工位，可切换 A 至 D，点“全波形”恢复全段视图。“报告目录”打开系统文件管理器。点“返回监控”继续操作，空闲时点“退出”关闭。
5. 修改编号、切换模式或再次启动会清空屏幕上的上批结果。每批在当前用户本地应用数据目录的 `Ate.Net/Simulation/<批次标识>/` 下保留独立记录。报告位于 `reports/<工位>/`，包含 JSON、CSV 和 HTML。点“历史”可按序列号、批次标识或本地日期（YYYY-MM-DD）筛选，切换步骤与日志。只读复核不会连接仪器。暂未自动清理，长期仿真需留意磁盘占用。

## 工程模式

通过“工程”选择 STD 或 PLUS。当前模拟产品共享采集与 RMS 分析。STD 的出厂上限为 2.500 V，PLUS 为 3.000 V，PLUS 默认在采集前增加电压读回。

- “编辑流程”只能编辑采集前的可选项，最多八项，可选择、上移或删除。触摸“统计范围”切换整段、前半和后半。界面保留完整波形，RMS 依据所选范围计算。返回草稿后可检查差异。
- “启用已发布版”丢弃当前未发布更改并选择该型号最新版本。“发布并启用草稿”追加一个新版本。“载入上一版”只加载旧内容，再发布才会生效。切换型号或离开工程设置不保存草稿。并发发布发生冲突时需重新打开工程设置。
- “设备与调试”使用当前启用的版本。依次点按工位、仪表及故障类型进行切换。可做自检、局部采集，或在统计步骤前停下后选择单步、继续或取消。断线、超时、波形帧错误或无效采样注入仅作用于 meter-c。重绑限本次调试，不改变连续运行工位配置。
- 发布目录位于本地仿真根的 `programs.json`。启动时目录损坏会禁用运行，保留离线历史入口。修复前应保留原文件用于核对。启动参数 `--operator` 关闭工程、复测及本地交付权限。未指定时为工程仿真模式。角色开关不能代替生产账户认证。

### 多项目判定和模拟负载

1. 点“工程”选择 PLUS，进入“判定项目”。点“全部启用”可一次加入六项默认规格，也可逐项选择，点“已关闭”启用。点“下限”或“上限”后用数字键盘输入，录入数值会启用当前项。首个数字替换选中值，负数可先按 ±。上下限均含边界，最多三位小数，判定使用未格式化的值。
2. 点 Ω 键修改电流和功率共用的标称阻值，支持 1 到 10000 Ω，默认 100 Ω。大屏右侧给出正常正弦波下的理论预估。点“写入草稿”后核对，再点“发布并启用草稿”。“放弃更改”会撤销本次判定编辑。默认程序和没有启用附加项的旧程序仅判定 RMS。
3. 用 PLUS 出厂 RMS 上限和下表默认规格，正常仿真时 A、B、C 合格，D 的 RMS 合格但有其他项目超限。使用主界面左下角模式键，依次切到 C 站断线、负载开路、阻值减半和正常。后两项只在启用电流或功率时出现。开路有有效零读数，断线没有读数。连续工位使用正常模式。
4. 按“结果复核”查看各项目的测量值、单位、上下限与判定。超限优先列出，发生一个超限后仍继续其他判定。历史重开使用当时记录。本地交付 JSON 包含启用的附加项以及实际使用的模拟负载模式和标称阻值。

| 测试项 | 默认范围 | 数据来源 |
| --- | --- | --- |
| 峰峰值 | 6 至 7 V | 统计区间最大值减最小值 |
| 平均值 | −0.1 至 0.1 V | 同一统计区间 |
| 最小值 | −3.5 至 −3 V | 同一统计区间 |
| 最大值 | 3 至 3.5 V | 同一统计区间 |
| 负载电流 | 20 至 25 mA | 模拟负载按 RMS / R 换算 |
| 负载功率 | 50 至 60 mW | 模拟负载按 RMS² / R 换算 |

模型假设电压源理想且负载为纯电阻。故障只改变模拟负载响应，波形不受反馈影响。电流、功率均由本次波形计算，不能充当独立仪表读数。

## 连续工位

1. 点“连续”打开单独的正常仿真会话。选择工位，点输入框后使用触屏键盘或键盘型扫码输入。回车或点“确认编号”装载，点“本站启动”接纳。未确认的输入不能用于启动。
2. 工位可独立运行、换件、取消。A 与 B 由同一资源代理协调共享仪表。C 和 D 都已装载不同的新编号且空闲时，可点“C + D 协调”。协调指软件级阶段门，硬件同步尚未接入。
3. 同一会话内拒绝同号再次作为首测接纳。工程人员可在原工位对独立运行显式复测。组内复测和跨会话重复号控制暂未开放。换件前先处理原件。
4. 所有工位退出后点“结束会话”，在“历史”查看。应用在每段约 64 条运行后等待全部退场并切换存储区，不覆盖历史。一个逻辑会话可包含多个存储区。各段的 `actions.jsonl` 记录角色、动作和运行标识。

## 复核与本地交付

“历史”按本地时间倒序显示记录，筛选框支持序列号、日期时间片段或存储批次 GUID。点“步骤 / 日志”切换耗时、异常与事件。点“统计”查看当前检索范围内的模拟运行数、合格、超限、待复核、复测和首测通过率。跨时段筛选会改变组内首条记录，禁止把筛选统计作为全生命周期良率。

工程模式可对已核验、已完成、有明确判定的仿真记录执行“本地交付”。在仿真根下的 `delivery/<存储批次>/<运行>/` 生成 `result.json`、`evidence.zip`、`prepared.json` 和 `received.json`。最后两项分别是准备和接收记录。再次交付同一记录会重核摘要并复用已生成文件。发生冲突时保留原件供检查。该操作不向远端发送数据，也不重新测试。报告、原始波形、审计与交付包均会占用本机存储空间。

## 自动验证

公开类型、局部绑定、组件制作、PCS 迁移、扩展与冻结回放的测试开关、准备条件和已核对结果见[数据视图与组件包实施记录](docs/data-view-acceptance.md)。带 `--published` 的检查请先按[构建与部署](#构建与部署)发布两个程序。

```powershell
dotnet build tests/Ate.Checks/Ate.Checks.csproj -c Release
dotnet run --project tests/Ate.Checks -c Release --no-build
dotnet run --project tests/Ate.Checks -c Release --no-build -- --products
dotnet run --project tests/Ate.Checks -c Release --no-build -- --managed --capture
dotnet run --project tests/Ate.Checks -c Release --no-build -- --runner-review --capture --sample
dotnet run --project tests/Ate.Checks -c Release --no-build -- --studio-menu --win32
dotnet run --project tests/Ate.Checks -c Release --no-build -- --platform
dotnet run --project tests/Ate.Checks -c Release --no-build -- --modules --published
dotnet run --project tests/Ate.Checks -c Release --no-build -- --sequence --win32
dotnet run --project tests/Ate.Checks -c Release --no-build -- --variables --win32
dotnet run --project tests/Ate.Checks -c Release --no-build -- --sdk --published --win32
dotnet run --project tests/Ate.Checks -c Release --no-build -- --instruments --win32
dotnet run --project tests/Ate.Checks -c Release --no-build -- --network --published --win32
dotnet run --project tests/Ate.Checks -c Release --no-build -- --debugger --win32 --capture
dotnet run --project tests/Ate.Checks -c Release --no-build -- --driver-probe
dotnet run --project tests/Ate.Checks -c Release --no-build -- --specifications --published --win32 --capture
dotnet run --project tests/Ate.Checks -c Release --no-build -- --signals --published --win32 --capture
dotnet run --project tests/Ate.Checks -c Release --no-build -- --monitor
dotnet run --project tests/Ate.Checks -c Release --no-build -- --quality --published --win32 --capture
dotnet run --project tests/Ate.Checks -c Release --no-build -- --reports --published --win32 --capture
dotnet run --project tests/Ate.Checks -c Release --no-build -- --operator --published --win32 --capture
dotnet run --project tests/Ate.Checks -c Release --no-build -- --plugins --published --win32 --capture
# 先按“独立分发和回退”生成两个应用 ZIP
dotnet run --project tests/Ate.Checks -c Release --no-build -- --deployment --win32
dotnet run --project tests/Ate.Checks -c Release --no-build -- --component-delivery --win32
dotnet run --project tests/Ate.Checks -c Release --no-build -- --win32
dotnet run --project tests/Ate.Checks -c Release --no-build -- --win32 --1080p --physical
dotnet run --project tests/Ate.Checks -c Release --no-build -- --only-measurements
dotnet run --project tests/Ate.Checks -c Release --no-build -- --only-cycles --cycles=60 --full
```

以上界面命令可省略 `--win32` 来使用离屏模式。实际桌面像素复验需同时保留 `--win32 --1080p --physical`，单独验证离屏 1080p 用 `--1080p`。部署测试省略 `--win32` 后执行命令行安装、运行和回退，跳过两个原生窗口的打开和退出。

`--platform` 单独验证脚本工作进程、资源互斥、故障、双产品连续运行、报告和历史回退。默认使用离屏窗口，`--win32` 使用真实 Win32 窗口。在支持截图的测试选项后追加 `--capture`，在忽略的 `build/validation/` 生成界面截图。测试只删除自己新建的临时仿真批次，用户运行数据独立保存。

默认覆盖 1920×1080、800×480、1024×600、1280×720 逻辑尺寸。单独使用 `--1080p` 选择大屏用例，加 `--physical` 时要求桌面工作区足以放下 1920×1080 客户区及边框。连续测试的 `--full` 启用六项判定、电压读回和八个附加读回。验证内容包括合成触摸事件、屏幕键盘输入和撤销、空号和重号、确认、正常及断线、取消、波形范围、按原始数据核对 RMS、工位切换、报告文件和仿真标识。部分校验用例直接设置编辑草稿。未验证实体触摸屏、扫码枪、厂商仪器、硬件同步、生产统计或实际工艺。

### 四类产品复验

默认使用 SimpleSharp 离屏窗口，不占用交互桌面。Studio 的四类产品建项和历史复核使用 1920×1080。常规验收中，Runner 界面默认使用 1280×720，追加 `--1080p` 时使用 1920×1080。需要验证原生窗口与桌面缩放时可另加 `--win32`。无论哪种渲染后端，测试都从 ZIP 单独安装 Runner 并在独立进程中运行四个虚拟产品。

先按“构建与部署”发布两款程序并用工具打包。需要保留现有归档和测量日志时，可以指定 `pack --output <zip-directory>`、`--acceptance --distribution=<zip-directory> --results=<validation-directory>`，分别替换为本轮压缩包目录和验证数据目录。使用最新发布内容，长测期间不要重建或更换已安装的二进制。以下命令从仓库根执行。先准备两个独立压缩包，执行端到端验收并生成示例，再做无间隔压力测试。下列常规流程不启动长测。

~~~powershell
python3 tools/deploy.py pack --version (git rev-parse --short HEAD) --check-revision
dotnet run --project tests/Ate.Checks -c Release --no-build -- --acceptance --1080p --capture --sample-products
python3 tools/validation/check-standalone.py --recovery
dotnet run --project tests/Ate.Checks -c Release --no-build -- --acceptance --stress=128
python3 tools/validation/check-endurance.py build/validation/products-stress.jsonl --distribution build/managed/publish
python3 tools/validation/test-acceptance.py
~~~

- `--acceptance` 在新工作区通过 Studio 控件创建空白工程、输入脚本、配置操作台、仿真并导出三个版本。输入来自[四套手写工程](tests/Ate.Checks/Fixtures/Products)，回退版复用首版内容。移除临时工程和发布目录后，从独立 ZIP 安装 Runner，运行 24 批和重开检查。另以 GUI 检查四个布局的录入、确认、混合判定、签收和 Studio 历史回查。文件对话框由测试注入路径。
- `--sample-products` 通过后把四个首版运行包放在 `build/managed/publish/VirtualProducts/`，压缩包 `build/managed/publish/Ate.VirtualProducts.zip` 含对应可编辑工程和说明。已存在的单个包必须与新包一致。只验证建项可用 `--author-products`，只验证 12 个脚本场景和独立计算可用 `--product-trial`。
- `check-standalone.py` 单独抽查可信的操作端交付。也可用 `--distribution <zip-directory>` 指定目录，只需 Runner ZIP 和示例 ZIP。使用 Python 3.10+、同目录的报告检查和上级的 deploy.py，在临时目录安装 Runner，仅取四个 .atepkg 文件。按示例编号模拟 16 批，检查装载后移走包文件、逐步确认、签收、恢复与重启排重，再验证十一种报告或签收错误，以及编号记录校验错误、重复行和截断尾行均会被拒绝。旧版 Windows 清单的签收不含完整运行包标识，验证对应的八种报告或签收错误。不会修改发行文件或用户数据。加 `--recovery` 可再用只有编号接纳记录的新目录复核中断恢复。逐个将旧号改为小写、调换工位，确认拒绝整批后其他新号仍可正常使用。
- `--stress=N` 和 `--soak-hours=H` 分别替换常规 24 批流程。持续耐久为单独场景，仅在需要长测时给 `--acceptance` 追加 `--soak-hours=H`。N 至少 96，是 32 的整数倍。H 范围为 8 至 24 的整数。两个模式都重新建项，使用同一已安装 Runner 进程和本机标准输入，按 32 批为一轮切换四个产品、版本和工位故障位置。平均每 12 秒模拟装一批，错误或取消后直接换新件。按完整轮次结束，可能略长于指定时长，之后另计重开核验时间。压力模式不加间隔。
- 可随时用 `python3 tools/validation/check-endurance.py --live` 查看已完成批次，缺少终报时仅作进度统计，不能证明进程仍在运行。重启或进程中断后需重新运行完整长测，不能拼接两个会话。完结后去掉 `--live`，独立复算批次、测量、采样、报告、预期判定、恢复时间上限、资源峰值和两段中位数。加 `--distribution build/managed/publish` 同时核对两个程序各自的发布清单、依赖、共享文件与独立数据目录，以及四个首版运行包、可编辑工程和示例清单。需要先用 `--sample-products` 生成同一版本的示例。对于 Git 提交号标签，还会从两个 ZIP 再次核对应用、引擎和 SimpleSharp 的托管程序集版本，复用 `tools/deploy.py` 的版本读取函数。
- `test-acceptance.py` 使用已通过的压力日志和以 Git 提交号标记的发布物。可将长测日志路径作为位置参数。先核验原件，再检查缺少终报、批次重复、数据计数变化、恢复超时、资源增长、回退不一致和发布版本混用等情况。所有反例都在内存中构造。
- 在长测或压力运行输出首批记录后，可从另一个终端执行 `python3 tools/validation/check-product-reports.py --follow build/validation/products-soak.jsonl`，压力模式改用 `products-stress.jsonl`。若用 `--results=<目录>` 另存日志，传入该目录中的日志路径，并加 `--validation-root build/validation` 指向测试程序创建临时批次的父目录。它只读已签收的批次，核对 JSON、CSV 和 HTML 的工位、编号、测量、限值、判定及波形附件，收到终报后退出。测试结束会清理临时批次，需在运行期间启动检查。也可将 Runner 中这四个示例的已签收批次目录作为位置参数，直接核对独立批次。限本例的编号约定与完整故障场景，取消应在 WAIT 的首次等待期间进行。
- 常规、压力与长测在 Runner 退出后自动重开历史，并在清理临时目录前调用独立 Python 脚本，逐批核对接纳与签收、JSON、CSV、HTML 和原始采样。压力与长测还对照逐批日志和完整运行包标识。检查失败时不会产生通过终报。可选的 `--follow` 适合在运行中提前发现差异。
- 验收边界和预设标准见[阶段记录](docs/goal.md)。按批核对原始数据和[独立参考](tests/Ate.Checks/Acceptance/ProductReference.cs)，自第 33 批起取 32 批与末尾 32 批比较。长测会临时保留每条历史和报告，启动时至少需 20 GiB 空间，建议按每小时 2 GiB 以上预留。在忽略目录 `build/validation/` 输出监测记录。验证完成后清理本次临时工作区，原始验证产物不进入 Git。

#### 对照长测的编号记录

使用自行保留的、仅含这四类示例且已全部签收的数据目录时，可单独复验。退出 Runner 后，把 `<runner-data>` 换为本次运行的数据目录，`<journal>` 换为对应压力或长测日志。运行中的 Runner 独占编号记录。未签收的接纳、重复编号、版本或工位不一致都会令复核失败。

~~~powershell
python3 tools/validation/check-product-reports.py --admissions "<runner-data>" --journal "<journal>" --reports
~~~

仅核对接纳、排重和签收时可省略 `--reports`。没有节拍日志的常规批次可省略 `--journal "<journal>"`。测试宿主已自动执行上述复核，临时数据清理后仍需用 `check-endurance.py` 校验压力或长测终报。
