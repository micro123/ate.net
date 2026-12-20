# ATE.NET 能力复用与 SimpleSharp 分层评估

> 本文保留迁移前的比较和建议。六个阶段的实现、当前依赖、设备 SDK 导出方式和验收范围见[组件接入与复验](simplesharp-integration.md)。

本次对照 ATE.NET `8ed4c29` 及评审时的工作区、SimpleSharp `aa6e3f5b`。Studio 的 C# 工程、编译器、托管工作进程和相关测试来自未提交改动。以下落点是建议。文中的 SimpleSharp 源码路径以其仓库根目录为基准，ATE.NET 链接以本文为基准。

## 结论

最值得从 ATE 提取的三项能力是代码编辑控件、可配置的 C# 编译与诊断、整周期谐波分析。开发顺序还要考虑已有实现。先让 ATE 使用框架的稳定统计器，再逐步合并单位目录。首个可独立交付的 GUI 成果是一个不依赖脚本引擎的代码编辑控件。

SimpleSharp 维护可独立运行、可明确验证的机制。ATE.NET 负责决定测试什么、哪些数据可以对外提供、谁能执行、如何判定与交付。沿用 SimpleSharp `docs/test-engine-extensibility.md` 和 ATE.NET [扩展宿主设计](extension-host-design.md) 的边界。下面按真实调用方、现有能力缺口和迁移风险排序。TestEngine 核心保持只引用 Core，普通 GUI 不加载编译器，Runner 执行已编译模块不需要 Roslyn。

| 顺序 | 能力 | 建议落点 | 先做什么 |
| --- | --- | --- | --- |
| 直接复用 | 采样统计 | 已有 Data.Analysis | ATE 改用已有统计器，保留选区和判定语义 |
| 首批 | 单位标识和换算 | 已有 Values | 先建 ATE 兼容目录，再补通用单位 |
| 首批 | C# 编译、诊断、确定性产物 | 已有 Scripting.CSharp | 增加可配置编译入口，保留当前默认行为 |
| 首批 | 多语言代码编辑 | 基于 Gui 的 TextBox 创建可选控件 | 分开文本交互和语言服务，先迁移只读预览 |
| 首批 | 指定阶次的谐波投影与失真率 | 已有 Data.Analysis | 先明确相位参考、基波来源、分析阶次与算法适用条件 |
| 第二批 | 回环通信与故障仿真 | Communication 或 TestEngine 的可选仿真库 | 分离通用试验工具，解除 Studio 对框架示例源码的直接依赖 |
| 第二批 | 消息分帧、交互式子进程 | 字节流读写工具和 Core.Processes | 先验证字节流，再做进程生命周期 |
| 第二批 | 设备和步骤的类型声明生成 | TestEngine 的可选工具或适配层 | 从现有契约只读生成，先支持一台万用表和一台示波器 |
| 第二批 | 测量序列、趋势、限值标记与读数 | Data、Gui.Charts 或可选测量控件 | 适配现有图表，补缺口，保持轻量部署 |
| 第二批 | 结构化输出选择与公开字段投影 | TestEngine 可选结果适配层 | 先统一字段可见性、行键和空值语义 |
| 观察 | 表达式、日志列表、步骤树、拾取辅助、历史数据读取 | 先在 ATE 内整理 | 明确 ATE 之外的实际调用方后再定公共接口 |
| 保留 | 工程与包格式、工位和批次业务、设备策略、PCS、MCP 与工作流 | ATE.NET 或其领域包 | 继续通过引擎提供的步骤、设备和报告接口接入 |

### 建议的交付顺序

1. 在 ATE 的信号和离线分析测试中固定下面的数值样本。先只改可视化 RMS，核对正常波形、非有限输入和限值附近的结果。统计器已随 Data.Analysis 引入，无需发布新版框架。
2. 在 SimpleSharp 交付一个可独立使用的代码编辑控件。用未安装 ATE、未加载 Roslyn 的 GUI 示例和 Studio 只读源码预览分别验收。语言服务可以随后接入。
3. 在 Data.Analysis 交付整周期谐波投影，让 ATE 谐波插件调用同一入口。同步整理单位映射，保留旧工程读写测试。两部分可独立发布。
4. 在 Scripting.CSharp 增加显式配置和语义分析入口。先对同一工程并行比较两条编译路径，核对诊断位置、入口、依赖、调试符号和运行包验证。编译器版本及旧包兼容方案确定后再替换 Studio 编译路径。

## 直接复用已有统计器

[可视化测量](../src/Ate.Engine/Visual/Signals.cs) 的 RMS 直接平方后求均值。[离线选区](../src/Ate.Engine/DataFiles/DataAnalysis.cs) 先求尺度再累计平方及中心矩。[信号分析](../src/Ate.Studio/SignalAnalysis.cs) 和 [质量分析](../src/Ate.Studio/QualityAnalysis.cs) 已使用 `SimpleSharp.SignalProcessing.SampleStatisticsAccumulator`。框架的 `Float64StatisticsStep` 也使用它。建议统一数值内核，保留调用方的有效性、选区及判定规则。

本机 Release 程序集直接调用 `Signals.Measure`、`DataAnalysis.Calculate` 与 `SampleStatisticsAccumulator.Snapshot`。输入按双精度构造，离线选区包含全部点。结果仅代表这些计算函数，未验证仪器能产生极端输入。

| 输入 | ATE 可视化 | ATE 离线选区 | SimpleSharp 统计器 |
| --- | --- | --- | --- |
| 3、4 | 总体标准差 0.5 | 样本标准差约 0.707107 | 两个属性分别与两侧一致 |
| 两个 1e−200 | RMS 为 0 | RMS 为 1e−200 | RMS 为 1e−200 |
| 两个 1e200 | RMS 为正无穷 | RMS 为 1e200 | RMS 为 1e200 |
| 1e16、1e16 + 2、1e16 + 4 | 总体标准差约 1.632993 | 样本标准差约 2.220446 | 总体约 1.632993，样本为 2 |

- 可视化 `StdDev` 对应总体标准差，选区 `Deviation` 对应样本标准差。单点只能得到总体标准差。缺失值、未执行、超限、仅供复核的限值带分别记账。原来要求输入有效的路径不能因为统计器跳过非有限值而放宽。
- [MeasurementSeries.Range](../src/Ate.Engine/MeasurementSeries.cs) 的显示区间包含两个端点。`Float64StatisticsStep` 使用从零开始的 `start` 与 `count`。先换算为索引再取 `count = last - first + 1`，空区间另行处理。
- 先用标准样本、极小值、大直流偏置和阈值相邻值做差分回归。计算改变时记录算法版本，历史判定和原始值不可被新算法静默重算覆盖。

## 首批　单位标识、展示与运算

[ScalarMath](../src/Ate.Engine/Visual/ScalarMath.cs) 维护换算族和乘除量纲。[LabPlan](../src/Ate.Engine/Scripts/LabPlan.cs) 另有单位白名单。SimpleSharp 的 `src/SimpleSharp.Values/Units.cs` 已提供精确比例、温度偏移、绝对温度和温差的区分。实测 `ScalarMath.Units` 的 29 个写法与 `UnitCatalog.Standard` 的 13 个 ID 按大小写严格比较，交集只有 `mV`、`V`、`A`、`Hz`、`kHz`、`MHz`、`ms`、`s`。其余 21 项需映射或补充定义。允许显示 SI 前缀并不自动注册带前缀的 ID。

| 含义 | 可视化换算表 | 脚本白名单 | 框架标准 ID | 处理方式 |
| --- | --- | --- | --- | --- |
| 电阻 | `Ω` | `Ohm` | 无 | 注册电阻量纲，读入时按来源映射，输出保留原文 |
| 微秒 | `µs` | `us` | 无 | 基于秒定义精确比例，统一计算 |
| 摄氏温度 | 无 | `°C` | `degC` | 明确绝对温度和温差，不能混用 |
| 比例 | `1`、`%` | `%` | `one` | 显式转换，1 对应 100% |

先用 `UnitCatalog.Standard.Definitions` 构建扩展目录，补齐 mA、W、kW、Wh 等常用电气单位。计数、索引与特定测量名由 ATE 解释。保留原文供旧工程读写和摘要核对。测试 `V × A → W`，同时保留 `kW / W` 的千倍比例，旧计算目前返回符号 `kW/(W)`。引擎的 `TestParameter.Validate` 严格核对单位，连接端口时仍应要求显式换算。功率因数、额定值、产品限值、显示位数和工艺判据由领域维护。

## 首批　扩展可选 C# 编译器

SimpleSharp 已有 `src/SimpleSharp.Scripting.CSharp/CSharpCompiler.cs`、`CSharpInputs.cs` 和 `CSharpCache.cs`。AppHost 的 `ModuleLoader` 与 `samples/SourceWorkbench` 是现成消费方。现有 API 已支持显式源码、引用、内容缓存、结构化诊断、输出 DLL/PDB 流和按需装载。ATE 工作区的 `src/Ate.Studio/Managed/ManagedCompiler.cs` 增加了另一组约束。

| 差异 | SimpleSharp 现有入口 | ATE 当前工作区 |
| --- | --- | --- |
| 编译环境 | Roslyn 5.0、C# 14 | Roslyn 5.6、C# 12、.NET 10 引用程序集 |
| 输出身份 | 按内容生成程序集名 | 先生成 BenchSdk，Meter 和 LoadSweep 分别引用它 |
| 编译策略 | 现有诊断、受限属性检查与缓存 | 开启溢出检查、警告作为错误、源码 SHA-256、入口检查、额外语义规则 |
| 使用方式 | 应用源码模块和带类型的扩展 | 生成 SDK、定位符号、补全、调试插桩、冻结镜像、独立进程执行 |

建议新增显式编译配置，包含程序集名称、语言版本、诊断策略、溢出检查、文档路径和校验算法。现有缓存键已包含源文件、引用和编译器模块标识。新增配置、生成源码和改写规则也应参与缓存，防止将调试产物当作发布产物。输出保留诊断、DLL、PDB 与依赖信息。语义查询和改写在可选编译层完成。默认入口及原有禁用项保持兼容。对不依赖 Roslyn 的执行端，只共享必要的产物描述和元数据校验逻辑。

`src/Ate.Engine/Managed/ManagedImage.cs` 对编译器版本、SDK、入口、引用、文档和绑定都有特定校验，当前明确要求 `5.6.0.0`。直接改用框架默认编译入口会改变产物契约。先对齐依赖和配置，在同一输入上对照诊断、PE、符号和包读取结果。编译器升级时单独处理旧包兼容，禁止为接入而删除校验。

`src/Ate.Engine/Managed/ManagedContract.cs` 的 DC/1 角色、`src/Ate.Studio/Managed/ManagedSdk.cs` 的电源台架、`src/Ate.Studio/Managed/ManagedProbes.cs` 的特定探针和发布准入留在 ATE。工作区的托管工程说明（`docs/managed-scripting.md`）与早期的独立多语言实验（`docs/managed-scripting-design.md`）用途不同。Python 替代驱动的实验不等同于 Studio 已具备 Python 项目支持。

## 首批　提取代码编辑控件

[ScriptEditor](../src/Ate.Studio/ScriptEditor.cs) 基于 TextBox，已用于脚本工作区、驱动开发、设备扩展源码预览、Agent 驱动差异和工作流 JSON。它有多个真实场景，适合作为第一个可见的框架成果。

- 通用控件负责行号、断点槽、当前行和选区、语法着色区间、标记和错误定位、滚动、补全请求与展示。复用现有 TextBox 的输入法、剪贴板、撤销及可访问性。
- 语言适配器提供单词和符号、签名、诊断范围、跳转及补全项。接口用文档版本和 UTF-16 位置描述范围。后台结果过期时丢弃，不能替换用户正在编辑的新文本。
- [SourceSyntax](../src/Ate.Studio/SourceSyntax.cs) 的台架用语、64 KiB 文件限制、F5 调试命令、当前工位与发布状态由 Studio 配置。核心控件不引用 Jint、Roslyn、TestEngine 或 ATE。
- 从只读源码预览开始，再迁移 JSON、JS 和 C# 编辑。覆盖中英文混排、代理对、组合输入、CRLF、横向滚动、缩放、只读、断点点击、撤销、跨文件定位和过期补全。

## 首批　整周期谐波分析

[谐波扩展](../src/Ate.Harmonics/HarmonicAnalysis.cs) 按指定基波和阶次直接投影，支持点数不为 2 的幂的整周期记录，输出每阶有效值、相位和总谐波失真率（THD）。[Studio 信号分析](../src/Ate.Studio/SignalAnalysis.cs) 调用框架的 `FourierSpectrum`，从频谱中找峰，并把二至五次谐波计入 THD。框架现有 FFT 要求点数为 2 的幂。补充指定频点的整周期投影，能覆盖现有 FFT 无法直接处理的记录。

用同一组 1,024 点、3,200 Hz 的采样做了对照。基波为 50 Hz，采用正弦参考，基波有效值为 1 V、相位 30°。三次和五次谐波有效值分别为 0.03 V、0.04 V。用 `x = 2πi / 64` 构造第 i 点，`i` 从零开始。

```text
0.3 + √2 × [sin(x + π/6) + 0.03 sin(3x − π/4) + 0.04 sin(5x) + a sin(7x)]
```

| 七次谐波有效值 a | Studio 矩形窗，最高五次 | 谐波扩展，最高八次 |
| --- | --- | --- |
| 0 V | THD 5%，基波相位 −60° | THD 5%，基波相位 30° |
| 0.12 V | THD 5%，基波相位 −60° | THD 13%，基波相位 30° |

上述结果符合各自约定。相位差来自余弦和正弦参考。失真率的差异来自阶次范围。建议在 Data.Analysis 增加纯数值接口，明确基波来源、相位基准、阶次、采样区间、整周期容差、无效相位和消除直流的处理方式。先保持两条算法分别可选，不能默认截短波形来满足 FFT 点数要求。以 [ExtensionChecks.SpectrumMath](../tests/Ate.Checks/ExtensionChecks.cs) 中的 4,000 点样本回归非二次幂长度、基波接近零、混叠、非整周期和取消。电压限制、列名、插件身份和 PCS 按额定电流判定的规则保留在 ATE。

## 第二批　按接口拆分

### 回环通信与故障仿真

[Studio 项目](../src/Ate.Studio/Ate.Studio.csproj) 直接链接编译 SimpleSharp 的 `samples/SimpleSharp.TestEngine.ScpiHost/ScpiLoopbackRack.cs` 与 `ScpiSimulationWorkspace.cs`。[程序目录](../src/Ate.Studio/ProgramCatalog.cs)、[调试入口](../src/Ate.Studio/ConsoleViewModel.Debug.cs) 和 [批次仿真](../src/Ate.Studio/SimulationBatch.cs) 均依赖它们。框架的 TestWorkbench 示例和 TestEngine 集成测试也在使用这套仿真环境。示例文件变动目前会直接影响 Studio 构建。

ATE 的 [SimulatedSource 和 VirtualWire](../src/Ate.DeviceRuntime/Simulation/SimulatedSource.cs)、[FrameSimulator](../src/Ate.DeviceRuntime/Simulation/FrameSimulator.cs) 进一步提供虚拟串口、内存响应、分段写入、延迟、断线和短帧。建议提取端点生命周期、请求与响应回调、分段发送、可控暂停、故障注入与调用记录。优先复用已有的 `IByteStream` 和 `CommunicationServiceProfile`。框架 `ScpiTcpServer` 面向已打开的 InstrumentRuntime，单独保留可产生错误帧的测试入口。

先让框架示例和 ATE 共用一组回环试验工具，再将四工位拓扑、设备名和测试计划作为样例或 ATE 配置传入。交付标准是 Studio 不再编译框架示例源码，TCP 和虚拟串口运行同一驱动可得到一致结果，且覆盖断线、超时、取消后释放、读回不匹配和共享仪器互斥。

### 进程与消息

`src/Ate.Engine/Managed/ManagedWorker.cs` 和 [StudioLink](../src/Ate.Studio.Mcp/StudioLink.cs) 使用小端长度前缀，[远端协议](../src/Ate.Remote/Protocol.cs) 使用大端，[JS 工作进程](../src/Ate.Engine/Scripts/ScriptWorker.cs) 使用行协议。SimpleSharp 的 `Gui.Diagnostics.Protocol/Framing.cs`、`Ipc/ActivationProtocol.cs` 与 `Gui.Automation.Protocol/BinaryProtocol.cs` 也有分帧逻辑。[仿真工作进程](../src/Ate.Studio/Collaboration/SimulationWorker.cs) 另有启动放行和退出确认。

第一步只抽取有长度上限的字节读写，按调用方保留字节序、空帧约定、终止语义和上限，验证旧客户端与新服务端互通。第二步再评估交互进程，覆盖并发排空、启动失败、超时、取消、等待退出、强制终止与状态未明。已有 `Core/Processes/ProcessRunner.cs` 适合一次性工具，捕获输出时会关闭标准输入。交互式调用需要保留双向流。进程退出、设备操作退出、设备状态已确认是三个独立结论。业务权限、MCP 消息、调试等待预算和运行票据仍由各自宿主管理。

### 类型与驱动开发

框架已经有设备方法、参数、领域类型、版本和运行时校验。ATE 的 [DriverDraft.Signature](../src/Ate.DeviceRuntime/Simulation/DriverDraft.cs)、[设备表单](../src/Ate.Engine/Devices/DeviceForm.cs)、[脚本驱动适配](../src/Ate.Engine/Scripts/ScriptDeviceExtension.cs) 需要反复遍历这些定义。先共享契约遍历和只读描述，验证多语言名称映射、重名冲突、枚举、记录、数组、可空、可选、单位和版本。再从同一份定义生成 C# 接口、类型提示与通用表单。应保留稳定的协议 ID，显示名和语言标识符不得代替协议 ID。

用万用表验证两个同为数值但单位不同的输出。用示波器验证通道枚举、嵌套时基和电压数组。一些有效范围只存在于 ATE 的 [DevicePrimitive](../src/Ate.Engine/Devices/DeviceProject.cs) 上，必须标明来自具体实现或工程的附加约束。额定量程、命令序列、工装接线和回读策略不进入通用接口。通用通信与仿真基础优先复用现有 Communication、Instrument 和 TestEngine.Communication。[具体仪器策略](../src/Ate.DeviceRuntime/Simulation/InstrumentPolicy.cs)和型号库独立分发。

### 测量视图、数据选择与导出

| 来源 | 通用部分 | 产品保留部分 |
| --- | --- | --- |
| [TrendPlot](../src/Ate.Controls/TrendPlot.cs)、[NumericReadout](../src/Ate.Controls/NumericReadout.cs)、[LimitGauge](../src/Ate.Controls/LimitGauge.cs) | 数值、单位、区间标记、缺失断点、游标、按实际时间或序号定位、保峰降采样 | 测项含义、超限颜色与文案、复核状态、工位与报告点击动作 |
| [OutputType](../src/Ate.Engine/Outputs/OutputType.cs)、[ViewSelection](../src/Ate.Engine/Outputs/ViewSelection.cs) | 版本化值类型、字段路径、按稳定行键选行、列和窗口的兼容检查 | 工况和工位选择、视图模板、默认展示、页面布局 |
| [OutputSnapshot](../src/Ate.Engine/Outputs/OutputSnapshot.cs)、[PublicValues](../src/Ate.Engine/DataFiles/PublicValues.cs) | 快照来源、版本、值是否可用、按声明递归投影、筛除非公开字段 | 公开授权、敏感信息策略、审计、文本隐藏和业务分享范围 |
| [PortableData](../src/Ate.Engine/DataFiles/PortableData.cs)、[PortableJournal](../src/Ate.Engine/DataFiles/PortableJournal.cs) | 分块校验、只读按需访问、显式时间轴、缺失或损坏状态 | `.atedata` 的多站清单、工位票据、计划展开坐标、可比性和批次日志含义 |

`Gui.Charts` 已公开 `WaveformView`、`TrendSeriesBuffer`、`TimelineView` 和 `NodeGraph`。`TrendPlotData` 是内部类型。先用现有组件承载相同场景，比较 54,000 点输入下的交互、峰值、缺失段和内存。避免让仅需要简单读数的 Runner 被迫引入整套图表。值投影先写一致性测试，验证嵌套私有字段、缺失采样与空值、表格行重排、类型版本变化和离线无插件场景。不可直接把带有默认视图、批次身份的完整 OutputType 移进 TestValue。

[本地交付](../src/Ate.Studio/LocalDelivery.cs) 已用框架的 TestDataPackage。它以单次运行与附件为中心。ATE 的便携副本承载多工位、公开字段、业务复核与比较，语义不同。先做索引及读取适配，保留两个格式。不得把选中范围显示为整次运行记录，不得用导出成功代替测量合格。

## 观察与明确保留

- [受限表达式](../src/Ate.Engine/Scripts/Formula.cs) 已被变量绑定、JS 调试和 C# 调试复用。适合先拆出纯求值、资源上限与结构化错误。作用域、脚本保留字、可见属性和变量解释交给宿主。暂不把它变成全框架的表达式语言。
- [日志列表](../src/Ate.Studio/Visual/LogView.cs)、[步骤展示](../src/Ate.Studio/StudioTimeline.cs)、[连线视图](../src/Ate.Studio/Visual/FlowGraph.cs) 可以提取跟随滚动、限量保留、筛选、层次和定位行为。优先组合现有列表、树和 NodeGraph。步骤移动是否合法、循环展开和故障跳转由 Studio 处理。
- [GUI 拾取](../src/Ate.GuiAutomation.Runtime/GuiElementPicker.cs) 的等待、取消和重新校验可做成客户端便捷方法。BeginPick、PollPick、会话退出与 GUI 计划检查已由框架提供。应用定位策略、目标批准、独立存储确认和目标台账留在 ATE。
- 扩展登记和冻结依赖可以共享元数据读取、版本检查等小工具。保留产品级扩展商店、安装信任、审批、部署清单与回滚。基础库不能因为读取历史或检查候选而执行插件。
- 工位接纳、序列号、批次票据、报告交付与重试、远程控制会话、Studio MCP 操作和标准工作流都是 ATE 的产品行为。PCS 检测条款、覆盖判断、设备型号及仿真模型宜保持为领域包。通用采集、计算与执行分别复用 Data、Instrument 和 TestEngine。

## 迁移验收

每个候选项先在 ATE 建行为基线，再给框架加独立测试，最后由 ATE 通过适配器切换。没有第二个使用点且涉及业务策略时，先留在产品内。对公共二进制、旧包或数值判定有影响的改动，要分别验证旧包读取、错误拒绝和回退。不要把控件、编译器和测试引擎的依赖绑到一起。

本次使用已有 Windows x64 Release 产物进行本机软件回归。复验时从 ATE.NET 根目录运行，按仓库构建说明将 `SIMPLESHARP_NATIVE_DIR` 指向当前平台的原生库目录。

```powershell
dotnet build tests/Ate.Checks -c Release
if ($LASTEXITCODE) { throw 'Ate.Checks build failed' }
$checks = 'build/managed/bin/Ate.Checks/release/Ate.Checks.dll'
$cases = @(
    '--signals','--long-waves','--private-outputs','--test-data','--variables',
    '--managed','--debugger','--driver-probe','--gui-host','--communication',
    '--power-source','--instruments','--outputs','--quality','--extensions'
)
foreach ($case in $cases) {
    dotnet $checks $case
    if ($LASTEXITCODE) { throw $case }
}
```

15 组均通过。覆盖信号分析、3,000 与 54,000 点长波形、质量统计、谐波扩展、17 种公开类型的 36 种视图组合、私有输出、四工位离线回放、变量、C# 工程与 Runner 界面、JS 调试、16 个驱动模板的 33 个类型化方法、通信与电源仿真、仪器面板、GUI 目标台账与工位提交。

在 SimpleSharp 根目录按同一原生库配置进行 Release 复验。以下命令假定使用标准的 `build/managed` 输出布局。测试工程按各自逻辑管理临时目录，脚本测试会打印本次临时数据目录，复核后仅清理本次输出。

```powershell
foreach ($name in 'SimpleSharp.Values.Tests','SimpleSharp.TestEngine.Integration.Tests','SimpleSharp.Scripting.Tests') {
    dotnet build "tests/$name" -c Release
    if ($LASTEXITCODE) { throw $name }
    $options = @()
    if ($name -eq 'SimpleSharp.TestEngine.Integration.Tests') { $options += '--temporary' }
    dotnet "build/managed/bin/$name/release/$name.dll" @options
    if ($LASTEXITCODE) { throw $name }
}
```

三个工程构建零警告、零错误。Values 通过 12,093 项检查，TestEngine 集成通过 119 项，C# 脚本通过 37 项。本文的极端数值、单位目录交集和 1,024 点谐波对照来自另外执行的函数级比较，未计入现有测试套件。

这些结果是迁移前的行为基线。未执行代码迁移、正式包兼容矩阵、物理仪器、跨架构或跨操作系统验证。原始产物不随 Git 保存。
