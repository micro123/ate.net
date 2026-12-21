# SimpleSharp 组件接入与复验

本文记录[迁移前评估](simplesharp-extraction-assessment.md)后完成的六个阶段。框架仓库的使用说明见 `docs/code-editor.md`、`docs/csharp-scripting.md` 和 `docs/measurement-and-test-components.md`。两个仓库需要配套构建。部署时用同一次发布的完整目录，保持托管程序集和原生 ABI 一致。

## 本轮性能复验

Windows x64、.NET 10、Release 下，Studio 为每个编辑会话分别保留驱动与测试过程的语义快照。台架绑定变化时更新引用。正式构建和调试插桩保持独立。运行以下命令可对照同一进程内每次重新分析与复用会话的开销。

```powershell
$env:DOTNET_TieredCompilation = "0"
dotnet run --project tests/Ate.Checks -c Release -- --managed --editor-performance
Remove-Item Env:DOTNET_TieredCompilation
```

过程侧 16 个文件，交替执行两条路径。预热两批后取九批平均单次耗时的中位数。本机一次对照中，补全 757 → 8.8 µs，签名查询 766 → 4.9 µs，编辑后诊断及规则检查 3.86 → 2.69 ms。未计入输入防抖和 UI 调度。另一次 `--monitor` 观察到离屏 200 万点跳转及 12 次缩放共 15.8 ms。原始输出和测试文件未提交。

- 已检查并发查询与后台诊断、切换台架、取消、调试及编译产物一致性。16 份设备模板导出内容摘要一致。配套框架的对照数据见 SimpleSharp 仓库 `docs/component-performance.md`。
- **未处理项**包括首次全量编译、跨文件语义检查剩余开销、真实子进程启动和往返延迟。Studio 仍执行每文件 64 KiB 的产品限制。
- **本轮未测试**包括最终修订的全套应用回归、重新打包后的独立安装和版本升级回滚、跨平台与 ARM64、真实仪器和串口、GPU、系统输入法、长时间运行以及冷启动分位数。下文既有部署记录仅代表此前对应版本。

## 从设备契约导出声明

在 Windows 的 Studio 目录运行以下命令。命令行不需要连接仪器。第二、三条命令示例要求输出子目录尚不存在。

```powershell
./Ate.Studio.exe --device-sdk
./Ate.Studio.exe --device-sdk meter ./meter-sdk
./Ate.Studio.exe --device-sdk scope ./scope-sdk
```

在源码仓库中可用 `dotnet build/managed/bin/Ate.Studio/release/Ate.Studio.dll` 替换 `./Ate.Studio.exe`。`--device-sdk` 单独使用会列出模板、协议 ID 和版本。[导出入口](../src/Ate.Studio/DeviceSdkCommand.cs)使用内置定义，不启动驱动。未知模板、无效参数或已存在的输出目录会返回退出码 2。

| 文件 | 使用方式 |
| --- | --- |
| `Contract.cs` | .NET 10 的类型化接口、参数、返回值和单位值类型。显式空值与可省略项分开表示。 |
| `contract.pyi` | Python 3.11 以上的类型存根，使用 Protocol、TypedDict、Literal 和 NewType。 |
| `contract.d.ts`、`contract.js` | 同目录使用，提供 TypeScript 声明及 JavaScript 的 `defineImplementation` 类型提示。 |
| `contract.md`、`contract.json` | 供人阅读的字段表和可机读契约，保留协议 ID 及语言别名。 |
| `ate-template.json` | 当前 ATE 模板的量程、默认值、表单字段等附加信息。 |

例如 `meter` 的 `measureVoltage` 和 `measureCurrent` 返回不同单位，`scope` 的 `capture` 规定通道、时基和电压数组。接口的调用、消息编解码和驱动实现由使用方提供。导出类型声明不会安装驱动，也不改变 Studio 当前支持的工程语言或 [DC/1 仿真台架](managed-scripting.md)。在运行时，设备表单和驱动草稿仍按原始契约、所选实现以及工位规则校验。

## 六个阶段的职责和兼容性

### 1　统计与单位兼容

[可视化节点](../src/Ate.Engine/Visual/Signals.cs)、[离线选区](../src/Ate.Engine/DataFiles/DataAnalysis.cs)和[测量序列](../src/Ate.Engine/MeasurementSeries.cs)使用同一个 `SampleStatisticsAccumulator`。可视化使用总体标准差，对空波形和非有限输入报错。离线选区使用样本标准差，保留缺测计数和包含两端的范围。观察带不改写测试判定。新执行计划在用到统计节点时记录 `scaled-statistics/1`，便携数据保留该方法标识。旧归档按原始记录回放。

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

独立分发按 [部署说明](../README.md#独立分发和回退)生成三份 ZIP。用 `python3 tools/validation/check-hosts.py --managed --device-system <Studio.zip> <Runner.zip> <Headless.zip>` 校验，替换三个路径。组件和版本切换使用 `--component-delivery --distribution=<zip-directory>` 与 `--deployment --distribution=<zip-directory> --previous=<previous-zips>`。本次使用本地工作区构建，未经对外发布。原始日志、临时安装包、波形及测试输出不随仓库保存。未在真实仪器、物理串口、生产工位或跨架构宿主上验收。
