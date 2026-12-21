# SimpleSharp 组件接入与复验

本文记录[迁移前评估](simplesharp-extraction-assessment.md)后完成的六个阶段。框架仓库的使用说明见 `docs/code-editor.md`、`docs/csharp-scripting.md` 和 `docs/measurement-and-test-components.md`。两个仓库需要配套构建。部署时用同一次发布的完整目录，保持托管程序集和原生 ABI 一致。

## Linux x64 复验

### 编辑与执行边界

以 ate.net `e7db084` 和 GuiNet `3fd41dc` 为对照。驱动与测试过程是两个独立的 Roslyn 编译单元，各自依赖同一份台架 SDK。Studio 只在完整编译快照身份相同时复用通过的检查，快照释放后不再单独保留结果。修改任一源文件都须重查所属编译单元的全部文件，包括未编辑的调用者。更换台架、文件集合或引用重新核对。保持编译诊断、领域规则、入口检查的原优先级。取消和失败都不能发布半成品。正式发布和调试仍从当前工程构建，单文件仍限制 64 KiB（按 UTF-8 计）。

托管工作进程只在专属线程上同步读写短帧。宿主仍能取消、超时并结束进程。核对了旧格式消息、意外断管、强制停止、并发查询、跨文件错误、台架切换，以及普通和调试构建的 PE 与 PDB。

### 复现步骤

按下文[软件复验](#软件复验)准备环境。在 Linux x64 上构建 Release 后执行以下命令。普通构建和仅预编译 Roslyn 的版本复用同一构建根，后者需要对应 RID 的运行时包和交叉编译器。

```bash
checks=build/managed/bin/Ate.Checks/release/Ate.Checks.dll
for i in {1..3}; do DOTNET_TieredCompilation=0 dotnet "$checks" --managed --editor-performance; done
for i in {1..21}; do dotnet "$checks" --managed --startup-performance; done
dotnet publish tests/Ate.Checks -c Release -r linux-x64 --self-contained false -p:SimpleSharpPrecompileRoslyn=true -p:SimpleSharpNativeDir="$SIMPLESHARP_NATIVE_DIR"
pub=build/managed/publish/Ate.Checks/release_linux-x64
for i in {1..21}; do dotnet "$pub/Ate.Checks.dll" --managed --startup-performance; done
```

SDK 11.0.101、.NET 10.0.16、Linux x64。编辑对照在同一进程交替测量每次完整分析和复用同一会话，预热两批，取九批平均单次耗时的中位数，再取三个进程的中位数。测试过程含 16 个源文件，另有独立驱动。未计输入防抖、界面调度或设备时间。

### 编辑会话的结果

| 工作（µs） | 基线会话 | 修订版每次完整分析 | 修订版会话 |
| --- | ---: | ---: | ---: |
| 补全 | 15.98 | 1,039.92 | 15.94 |
| 签名查询 | 9.60 | 1,072.09 | 9.82 |
| 修改过程并检查 | 5,940 | 7,741 | 5,395 |
| 修改驱动并检查 | 未单列 | 7,381 | 1,449 |
| 未改源码重复检查 | 未单列 | 7,841 | 3.10 |

补全和签名在基线中已经复用会话，本轮变化小。只编辑驱动时，可跳过未变的过程编译单元。改动过程中的一个文件仍要检查受影响的其他文件。重复检查的耗时只适用于**已经完整通过**的同一快照。

### 首次构建与真实工作进程

每种配置启动 21 个独立新进程。每次首次构建内置负载扫描示例，启动实际 Studio 工作进程，检查电源、负载、电压、电流和功率判定。排除预热 4 个点后，每进程对 64 点的 256 次往返分别求 P50 和 P95，表中往返栏取这两个统计量的进程间中位数。构建、就绪按 21 个样本给出 P50 和 P95。均使用默认分层编译，未清系统文件缓存。

| 配置 | 构建 P50 / P95（ms） | 首次请求就绪 P50 / P95（ms） | 往返 P50 / P95（µs） | 退出 P50（ms） | 父进程峰值中位数（MiB） |
| --- | ---: | ---: | ---: | ---: | ---: |
| 基线 | 1,441 / 1,559 | 114.8 / 120.6 | 34.3 / 64.5 | 17.0 | 133.1 |
| 修订版普通构建 | 1,508 / 1,835 | 118.1 / 212.0 | 22.4 / 36.8 | 16.8 | 133.3 |
| 修订版仅 Roslyn 预编译 | 679 / 717 | 112.3 / 120.6 | 21.1 / 33.6 | 17.0 | 134.7 |

同一示例的测试过程程序集及调试符号在 63 次构建中摘要一致。常规构建的首次延迟和进程就绪没有稳定降低，部分样本出现较大抖动。工作进程稳定运行后的往返中位数下降。选择 `-p:SimpleSharpPrecompileRoslyn=true` 后首次编译约减半，计时不包含启动 Studio 界面。Linux x64 的 Studio ZIP 从 13.0 增至 20.7 MiB，清单内文件从 37.5 增至 54.4 MiB。对照同版普通包，只有两份 Roslyn DLL 不同。Runner 和 Headless 保持不携带编译器。

### 功能回归与安装包

- SDK 10.0.116、11.0.101 均能构建两仓库的 Release 解决方案。SDK 10 需要对应的 ASP.NET Core 10 目标包，执行 HTTP 适配器还需要 ASP.NET Core 10 运行时。本次用本地缓存补齐，没有修改系统安装。SDK 11 也通过 Debug 构建。
- 最后复跑 31 组，全部通过。除下文 15 组核心回归外，还包括编辑器、PCS 模型、监视、设计器、页面、远端控制与调试、运行核心、动态工位、桌面和菜单、远端双方界面、检测项开发与执行界面、双工位设备系统。另已通过 Studio MCP 标准输入输出与 HTTP 工作流。核对了 16 套 SDK、33 个方法的 Python、JavaScript 和 TypeScript 声明。数据文件在两种文件系统上测试容量预留，按实际承载结果目录的挂载点判断。PCS 在五类完整仿真、30 种选择组合中核对调用和通道。旧文件如需重建，见[历史另存与复验](test-data-files.md#pcs-归档复验)。
- 最终 Linux x64 独立包执行 `check-hosts.py --managed --device-system`。桌面和无界面 Runner 都执行了 Studio 生成的两版冻结 C# 包，核对了四工位、关断、超限、报告和损坏包拒绝。另用环回 TCP 和虚拟串口各做双工位四设备仿真，检查仪器电路和协议示例。旧版安装、升级、回退各运行四工位，两种 Runner 合计核对 24 份报告。组件交付检查还核对了移除应用后保留的 10 份归档。
- `python3 tools/validation/check-domains.py --checks "$checks" --cross-rid linux-arm64 --cross-rid win-x64` 覆盖 Runtime、Viewer、Designer 分层、离屏视图回退和包依赖。Windows x64 Headless 只做交叉发布、清单与二进制核对。

### 从 x64 Studio 到 ARM64 Headless

在 Linux x64 安装 Studio，将声明式和 C# 两个示例冻结后交给 Linux ARM64 的无界面 Runner，最后在 x64 重新打开。四工位声明式示例记录 184 条事件和 49 个样本，D 工位按设计超限。四工位 C# 示例记录 204 条事件和 36 个样本，逐站核对 9 步、14 个操作、日志和报告。脚本还检查两个声明式领域包和 JS 标量求值。第二份临时安装仅为 QEMU 子进程放置启动脚本，仍执行原 ARM64 应用和程序集。

先按部署说明生成 ZIP。下面的 `studio`、`runner`、`sysroot`、`dotnet_arm64` 分别指向 Linux x64 Studio 包、Linux ARM64 Headless 包、带动态加载器的 ARM64 根文件系统和完整 ARM64 .NET 根目录。使用本机生成的可信示例。

```bash
python3 tools/validation/check-arm64-runner.py "$studio" "$runner" --sysroot "$sysroot" --dotnet-root "$dotnet_arm64"
```

要在 QEMU 上追加双工位、每站四个 JavaScript 设备进程的仿真，可用以下命令生成独立的 Headless 测试包并运行。这里使用匹配的 .NET 10.0.14 ARM64 运行时与交叉编译包，`studio`、`sysroot`、`dotnet_arm64` 与上文相同。Runner 的整包 ReadyToRun 和上文 Studio 的 Roslyn 选项相互独立。

```bash
dotnet publish src/Ate.Runner.Headless -c Release -r linux-arm64 --self-contained false \
  -p:PublishReadyToRun=true -p:RuntimeFrameworkVersion=10.0.14
out=build/validation/arm64-delivery
python3 tools/deploy.py pack --app Ate.Runner.Headless --rid linux-arm64 --version checks-precompiled --output "$out"
QEMU_CPU=cortex-a76 QEMU_SET_ENV=DOTNET_TieredCompilation=0,DOTNET_JITMinOpts=1 \
  python3 tools/validation/check-arm64-runner.py "$studio" "$out/Ate.Runner.Headless-linux-arm64.zip" \
  --sysroot "$sysroot" --dotnet-root "$dotnet_arm64" --device-system
```

普通包在 QEMU 下首次请求曾超过产品的 8 秒上限，即使整包预编译也有超时样本。以上参数只用于用户态模拟，未改生产超时和默认发布方式。两站均执行 45 步、24 个设备操作，核对工位与条码对应、四个设备角色及两份报告。x64 回读一个 `.atedata`，含 292 条事件和 62 个样本。该结果说明跨架构读写和脚本调用可用，不能据此预测真机启动时间。

本轮没有实机 Windows、ARM64 板卡、物理串口、生产设备或耐久验收。没有清空磁盘缓存。原始测试输出、临时包和安装目录不随仓库保存，未对外发布。

## 前一轮 Windows 记录

Windows x64、.NET 10、Release 下，Studio 为每个编辑会话分别保留驱动与测试过程的语义快照。台架绑定变化时更新引用。正式构建和调试插桩保持独立。运行以下命令可对照同一进程内每次重新分析与复用会话的开销。

```powershell
$env:DOTNET_TieredCompilation = "0"
dotnet run --project tests/Ate.Checks -c Release -- --managed --editor-performance
Remove-Item Env:DOTNET_TieredCompilation
```

过程侧 16 个文件，交替执行两条路径。预热两批后取九批平均单次耗时的中位数。本机一次对照中，补全 757 → 8.8 µs，签名查询 766 → 4.9 µs，编辑后诊断及规则检查 3.86 → 2.69 ms。未计入输入防抖和 UI 调度。另一次 `--monitor` 观察到离屏 200 万点跳转及 12 次缩放共 15.8 ms。原始输出和测试文件未提交。

- 已检查并发查询与后台诊断、切换台架、取消、调试及编译产物一致性。16 份设备模板导出内容摘要一致。配套框架的对照数据见 SimpleSharp 仓库 `docs/component-performance.md`。
- **当时的未处理项**包括首次全量编译、跨文件语义检查剩余开销、真实子进程启动和往返延迟。Studio 仍执行每文件 64 KiB 的产品限制。
- **当时的未测场景**包括最终修订的全套应用回归、重新打包后的独立安装和版本升级回滚、跨平台与 ARM64、真实仪器和串口、GPU、系统输入法、长时间运行以及冷启动分位数。下文既有部署记录仅代表此前对应版本。

## 从设备契约导出声明

在 Windows 的 Studio 目录运行以下命令。命令行不需要连接仪器。第二、三条命令示例要求输出子目录尚不存在。

```powershell
./Ate.Studio.exe --device-sdk
./Ate.Studio.exe --device-sdk meter ./meter-sdk
./Ate.Studio.exe --device-sdk scope ./scope-sdk
```

在源码仓库中可用 `dotnet build/managed/bin/Ate.Studio/release/Ate.Studio.dll` 替换 `./Ate.Studio.exe`。`--device-sdk` 单独使用会列出模板、协议 ID 和版本。[导出入口](../src/Ate.Studio/DeviceSdkCommand.cs)接受内置模板名或本地 `.atedevice` 定义路径，不启动驱动。未知模板、无效参数或已存在的输出目录会返回退出码 2。

| 文件 | 使用方式 |
| --- | --- |
| `Contract.cs` | .NET 10 的类型化接口、参数、返回值和单位值类型。显式空值与可省略项分开表示。 |
| `contract.pyi` | Python 3.11 以上的类型存根，使用 Protocol、TypedDict、Literal 和 NewType。 |
| `contract.d.ts`、`contract.js` | 同目录使用，提供 TypeScript 声明及 JavaScript 的 `defineImplementation` 类型提示。 |
| `contract.md`、`contract.json` | 供人阅读的字段表和可机读契约，保留协议 ID 及语言别名。 |
| `ate-template.json` | 当前模板的量程、默认值、表单字段等附加信息。[系列驱动](driver-families.md)还提供型号表、专属方法、共同动作和参数交集。 |

例如 `meter` 的 `measureVoltage` 和 `measureCurrent` 返回不同单位，`scope` 的 `capture` 规定通道、时基和电压数组。接口的调用、消息编解码和驱动实现由使用方提供。导出类型声明不会安装驱动，也不改变 Studio 当前支持的工程语言或 [DC/1 仿真台架](managed-scripting.md)。在运行时，设备表单和驱动草稿仍按原始契约、所选实现以及工位规则校验。

## 六个阶段的职责和兼容性

### 1　统计与单位兼容

[可视化节点](../src/Ate.Engine/Visual/Signals.cs)、[离线选区](../src/Ate.Engine/DataFiles/DataAnalysis.cs)和[测量序列](../src/Ate.Engine/MeasurementSeries.cs)使用 `SampleStatisticsAccumulator`。建立测量序列索引时仅统计有效点数、极值、均值和 RMS，显式跳过标准差。可视化使用总体标准差，对空波形和非有限输入报错。离线选区使用样本标准差，保留缺测计数和包含两端的范围。观察带不改写测试判定。新执行计划在用到统计节点时记录 `scaled-statistics/1`，便携数据保留该方法标识。旧归档按原始记录回放。

[兼容目录](../src/Ate.Engine/MeasurementUnits.cs)保留可视化菜单的 29 种写法和原顺序。脚本中的 `Ohm`、`us` 和可视化中的 `Ω`、`µs` 各自沿用原来的准入规则。`°C` 映射到 `degC`，`1` 映射到 `one`，`%` 映射到 `percent`。端口单位仍然严格核对。异量程需要显式换算，原有的 `kW/(W)` 标签保持不变。

### 2　通用代码编辑器

[ScriptEditor](../src/Ate.Studio/ScriptEditor.cs) 是 `SimpleSharp.Gui.CodeEditor` 的适配器。框架负责文档、选择、输入法、行号、断点槽、着色区间、诊断、补全弹窗和执行行。Studio 提供语言识别、工程限制、语义分析和调试操作。过期的诊断和补全不会覆盖后续编辑。只读源码仍可选择和复制。

通用编辑器以不可变分块文档处理大文件。设置 `Document` 后按可见行排版，使用快照查找和保存。Studio 的可编辑脚本继续执行单文件 64 KiB UTF-8 限制。大文件压力测试只衡量独立编辑器，不能据此推断可把同样大小的文件编入 ATE 运行包。

### 3　工程单位、指定频点与谐波

`SimpleSharp.Values.EngineeringUnits` 在保留标准目录的前提下提供工程单位、乘除量纲和比例。[谐波扩展](../src/Ate.Harmonics/HarmonicAnalysis.cs)使用 `HarmonicSpectrum.Project` 对完整整周期电压记录投影，允许 2 至 32 阶，首样本正弦参考。[Studio 信号分析](../src/Ate.Studio/SignalAnalysis.cs)沿用 FFT 寻峰和余弦相位，矩形窗时调用 `Ratios` 统计到五次。加入七次分量后，两条路径的 THD 可能不同。框架另提供 `ProjectFrequency` 单测指定频点。

### 4　C# 语义分析与编译

[ManagedCompiler](../src/Ate.Studio/Managed/ManagedCompiler.cs) 通过 `CSharpCompiler.Analyze` 和 `Emit` 创建及发射 Roslyn 快照。固定 Roslyn 5.6.0、C# 12、程序集名称和引用顺序，使用无 BOM 的 UTF-8、SHA-256 文档校验、可空检查、溢出检查及警告视为错误。入口、领域诊断、调试探针、SDK 缓存和[冻结镜像校验](../src/Ate.Engine/Managed/ManagedImage.cs)仍由 ATE 维护。Runner 和 Headless 执行已经冻结的程序集，无需编译器。

### 5　仿真、子进程与分帧

Studio 引用 `SimpleSharp.TestEngine.Simulation`，已取消对框架示例源码的链接编译。电源、帧协议和温度探头使用 `SimpleSharp.Communication.Simulation` 的虚拟字节流或 TCP 回环。设备指令及状态由各自模型实现。

JavaScript、C#、协作试跑进程使用 `InteractiveProcess`。托管工作进程、远端协议与 Studio MCP 使用 `LengthPrefixedFrames`，各协议保留原有字节序和长度限制。进程退出、设备调用结束、设备关断回读需要分别确认。软件仿真的回读结果只描述模拟设备。

### 6　设备 SDK、测量与结果投影

`SimpleSharp.TestEngine.CodeGen` 为 Studio 提供 SDK 导出。`TestParameterSet` 共用参数路径、表单值组装和引擎校验。[监视控件](monitoring.md)通过 `SimpleSharp.Gui.Measurement` 和 `MeasurementTrace` 显示数值、限值及趋势，保留原始序号、时间和缺测间断。颜色、文案和复核操作由 ATE 解释。

[输出类型](../src/Ate.Engine/Outputs/OutputType.cs)、[字段选择](../src/Ate.Engine/Outputs/ViewSelection.cs)和[公开数据导出](../src/Ate.Engine/DataFiles/PublicValues.cs)使用 `SimpleSharp.TestEngine.Results`。投影前校验完整输入，只复制公开字段。稳定行键在重排后仍可定位。工位、批次、视图模板、默认布局及 `.atedata` 格式仍由 ATE 维护。

## 软件复验

按 [README 的构建说明](../README.md#构建与部署)设置本机框架和原生库。以下命令从本仓库根目录运行。多语言校验需要 Python 3.11 以上、Node 和 TypeScript 5，若 `tsc` 不在 PATH 中，可传 `--tsc-js <typescript>/bin/tsc`，将占位符换为本机安装目录。

```powershell
dotnet build Ate.slnx -c Release
$checks = "build/managed/bin/Ate.Checks/release/Ate.Checks.dll"
foreach ($suite in @("signals","long-waves","private-outputs","test-data","variables","managed",
    "debugger","driver-probe","gui-host","communication","power-source","instruments","outputs","quality","extensions")) {
    dotnet $checks "--$suite"
    if ($LASTEXITCODE) { throw $suite }
}
dotnet $checks --managed --editor-only
dotnet $checks --pcs --model-only
dotnet $checks --monitor
python3 tools/validation/check-device-sdk.py
```

Windows x64 Release 的上述 15 组回归通过。另通过编辑器专项、PCS 模型、监视、设计器、页面、远端协议和多语言声明检查。关键对照如下。

| 场景 | 实测 |
| --- | --- |
| RMS 和标准差 | `1e-200`、`1e200` 的等值输入保持原幅值，`1e16` 起步、间隔 2 的三个样本标准差为 2。限值两侧相邻浮点数判定正确。 |
| 工程兼容性 | 全部 841 组可视化单位对与原比例或拒绝规则一致，Schema 1 工程读写后摘要一致。 |
| 波形与公开输出 | 四工位 3,000、54,000 点波形归档逐点一致，记录统计方法。17 种公开类型、36 种视图组合及无插件回放通过。 |
| C# 编译 | [并行对照测试](../tests/Ate.Checks/ManagedChecks.CompilerParity.cs)核对原路径与新路径的错误位置，以及 BenchSdk、Meter、LoadSweep 在发布与调试场景的 PE 和 PDB，字节一致。 |
| 设备 SDK | 16 个模板、33 个方法。C# 接口可共同编译，Python 存根、JavaScript 模块和 TypeScript 严格校验通过。错误的单位和通道被拒绝。 |
| 交付 | [独立宿主验证](../tools/validation/check-hosts.py)覆盖三宿主部署、TCP 和虚拟串口、两个冻结版本的四工位执行及报告。组件交付和旧包升级、回退通过。 |

独立分发按 [部署说明](../README.md#独立分发和回退)生成三份 ZIP。用 `python3 tools/validation/check-hosts.py --managed --device-system <Studio.zip> <Runner.zip> <Headless.zip>` 校验，替换三个路径。组件和版本切换使用 `--component-delivery --distribution=<zip-directory>` 与 `--deployment --distribution=<zip-directory> --previous=<previous-zips>`。上述 Windows 记录使用当时的本地工作区构建，未经对外发布。原始日志、临时安装包、波形及测试输出不随仓库保存。该轮未覆盖真实仪器、物理串口、生产工位或跨架构宿主。
