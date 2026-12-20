# Studio 强类型驱动和测试过程设计

**状态**　本文保留早期方案及[独立验证程序](../tools/validation/managed-scripting/Check.ps1)的试验记录。Studio 已接入 DC/1 仿真工程、Roslyn、自动生成的设备 SDK 和源码调试，独立 Runner 与 Headless 可执行相应的冻结包。当前使用方法和验收范围见 [C# 仿真工程](managed-scripting.md)。下文 Python 驱动仍属于独立原型，示例 DLL 仅供验证程序加载。

## 设计中的工程师工作流程

以直流模块负载扫描为例。仪器工程师维护万用表的通信实现，测试工程师只依赖电压和电流测量能力。更换同接口的驱动时，可保持测试过程的源码和程序集不变。产品规格、工位映射和设备授权随工程单独管理。

1. 在 Studio 新建驱动库，选择万用表接口和版本。编辑器列出所需方法、输入输出、单位和本次允许使用的服务。[Meter.cs](../examples/managed-scripting/Meter.cs) 演示了两个异步测量方法。
2. 在测试工程绑定电源、电子负载和万用表。Studio 依据绑定生成当前工程的类型声明、测试项和规格引用。[LoadSweep.cs](../examples/managed-scripting/LoadSweep.cs) 演示循环、检查与超限退出。独立实验使用手写的 [BenchSdk](../tools/validation/managed-scripting/BenchSdk.cs)。正式 DC/1 工程由 [ManagedSdk](../src/Ate.Studio/Managed/ManagedSdk.cs) 根据台架配置生成接口。
3. 编辑时显示参数、返回字段、单位、定义位置和错误行列。运行前执行全工程检查，列出未覆盖分支中的类型错误。动态输入、通信返回、工位状态及是否满足规格在运行时继续核对。
4. 编译并用当前源码快照试跑。将步骤、角色、迭代、参数和实际读数与源码位置关联。失败时能从报告定位同版源码。修改草稿时保留正在执行的旧版本；重新编译失败时禁止把上次成功的程序集作为本次结果运行。
5. 发布时冻结本次选用的实现。正式运行先核对依赖和授权。查看历史只读取存档，不能因浏览报告而装载用户代码。

以下代码摘自示例。功率由电压与电流相乘得到，传入错误的单位类型会产生编译诊断。

```csharp
await bench.SetLoadAsync(point, token);
var voltage = await bench.MeasureVoltageAsync(token);
var current = await bench.MeasureCurrentAsync(token);
if (!await bench.CheckPointAsync(voltage, current, voltage * current, token))
    break;
```

## 语言与执行边界

| 入口 | 开发时 | 执行时 |
| --- | --- | --- |
| C# 驱动库、过程库、公共计算库 | 多个普通 `.cs` 文件经 Roslyn 生成 DLL 与 Portable PDB | 独立 .NET 工作进程接收本次允许的接口 |
| Python 驱动或算法 | 从同一接口生成类型声明，另配置静态检查和依赖环境 | 独立 Python 进程通过相同的方法和数据协议通信 |
| 现有 JavaScript / 可选 TypeScript | 继续支持旧工程，可按台架、测试项和作用域提供类型声明 | 兼容的脚本继续使用现有 Jint 工作进程 |
| 图形化步骤 | 从接口生成端口，关联同一套规格 | 通过相同的宿主资源管理、判定和归档机制执行 |

当前[设备驱动](../src/Ate.DeviceRuntime/Extensions/DeviceModules.cs)由 `TestDeviceInterface` 和 `TestDeviceMethod` 定义。现有[脚本台架](../src/Ate.Engine/Scripts/LabPlan.cs)通过路由、测试项库与[脚本 SDK](../src/Ate.Engine/Scripts/Sdk/flow.js)分发虚拟命令。两者需要显式适配。不能把测试项的结果单位推作命令的输入单位。例如采集 128 个电压样本，参数是数量，结果是伏特。旧脚本直接调用的自定义命令也不一定登记在测试项库里。

建议以版本化接口为共同定义。保留原始角色 ID、方法 ID、参数的必填和可空语义、枚举、记录、数组、单位、有效范围、领域类型身份及版本。为不同语言生成合法名称并检查碰撞，跨进程使用稳定 ID。波形还要保留时钟、采样间隔、起始位置和缺失状态。大数据量走受控的数据引用，避免把整条波形放进调用消息。

驱动只处理本次方法对应的通信。过程可以调用已绑定角色、运算、分支和提交测量，不能自证仪器已经关闭，也不能直接改写最终合格记录。宿主在首次受保护操作之前登记清理，负责调用顺序、租约、超时、取消、数据验证、规格比较和独立回读。设备状态未确认时保留隔离。可静态表达的步骤可以生成图形工程；依赖运行时分支的完整过程应保留源码入口和逐次调用记录，不承诺任意 C# 与图形流程无损互转。

## Studio 中的 Roslyn 编译服务

- 由 Studio 管理编译服务。输入包含草稿快照、生成的接口源、语言版本、目标框架、编译选项、固定的[目标框架引用程序集](https://learn.microsoft.com/en-us/dotnet/standard/assembly/reference-assemblies)和获准的依赖。应用范围内复用语法树和元数据引用。文本变动时取消旧请求，按工程修订和文件版本应用诊断。
- 使用 [Roslyn 语义模型](https://learn.microsoft.com/en-us/dotnet/csharp/roslyn-sdk/compiler-api-model)解析接收者、重载和符号。编辑器再接入补全、签名帮助、跳转与查找引用。确定的常量越界、遗漏异步等待和不允许的并发设备调用需要专门规则。仅靠数值类型不能证明 31 V 符合 0–30 V 的设备限制。
- 使用 `CSharpCompilation` 和 [Emit](https://learn.microsoft.com/en-us/dotnet/api/microsoft.codeanalysis.compilation.emit) 生成普通类库和调试符号。校验入口、接口版本、引用和文件清单时只读取编译符号或元数据。自动检查不执行脚本、用户构建目标、用户提供的分析器或生成器。试跑使用独立进程。程序集装载上下文只能分离依赖，不能提供不可信代码的安全边界，参见 [Microsoft 插件指南](https://learn.microsoft.com/en-us/dotnet/core/tutorials/creating-app-with-plugin-support)。
- 建议把编译器和目标框架引用包放在 Studio 开发组件中。正式 Runner 只部署所选工作进程、运行时和已锁定的实现。含原生依赖的仪器库另核对目标平台与进程位数。编译成功不构成现场运行授权。
- 发布清单需关联源码摘要、接口版本、编译器与选项、引用与依赖摘要、DLL、PDB 和入口。依赖变更后重新编译受影响模块。同版本 SDK 且接口一致时，替换驱动只需更新实现和授权，不要求重编译过程。现有[托管算法登记](../src/Ate.Engine/Components/ExtensionStore.cs)和[设备扩展审批](device-projects.md)继续按各自的职责执行。新型过程程序集需要明确的包版本和旧 Runner 拒绝策略。

## 独立验证

从仓库根目录执行，复用现有 Release 输出。示例使用本地可信源码、包含 Roslyn 的 PowerShell 7、.NET 10 引用包和运行时。跨语言组另需 Python 3.10 或更高版本。

```powershell
dotnet build tests/Ate.Checks -c Release
pwsh -NoProfile -File tools/validation/managed-scripting/Check.ps1
```

只检查 C# 时追加 `-CSharpOnly`。Python 命令名不同可附加 `-Python python`。未自动发现引用包时可用 `-ReferenceDirectory "<reference-pack>/ref/net10.0"`，将占位符替换为本机 .NET 10 引用包目录。输出写入忽略目录 `build/validation/typed-scripts/managed/`。检查程序会执行示例，请勿直接替换成不可信源码。

**本机软件验证**　Windows x64、Roslyn 5.9、C# 12、.NET 10、Python 3.15。使用[编译脚本](../tools/validation/managed-scripting/Compile.ps1)生成 SDK、万用表、测试过程以及验证宿主和工作进程。两次编译的 SDK、驱动和过程 DLL 与 PDB 各自逐字节一致。PDB 读取到驱动查询与过程加载语句的源码行列。语义模型能区分 `IBench` 的五个方法和驱动通信方法。四处独立的错误注入分别产生 CS0029、CS1503、CS1061 和 CS4014，最后一项按警告升级为错误。

同一个 `LoadSweep.dll` 分别配合 C# 和 [Python 万用表](../examples/managed-scripting/meter.py)。每种驱动用同一宿主、同一组连接和同一个驱动进程连续完成下列四次单站仿真。由真实的 `TestEngineHost` 执行，设备接口复用 `Ate.Power`。模拟电路、消息和流程核对逻辑仅为本验证程序所用。

| 场景 | 两种驱动的结果 | 复核 |
| --- | --- | --- |
| 0、0.5、1 A | Completed / Pass | 4.990、4.975、4.960 V，功率为 0、2.4875、4.960 W |
| 末点改为 2 A | Completed / Fail | 4.930 V 低于 4.950 V 下限，9.860 W |
| 设置 0.5 A 后取消 | Cancelled / Indeterminate | 独立关闭负载和电源并回读两者状态 |
| 取消后恢复 1 A 末点 | Completed / Pass | 同一组连接可以继续使用 |

[验证宿主](../tools/validation/managed-scripting/Host.cs)检查各次执行状态、操作退场和清理记录，重开历史核对已完成运行的电压、电流与功率数组。两种驱动各通过上述四个场景。取消时记录 11 次设备操作，其余各次记录 16 次，最后四次依次为关闭负载、关闭电源、回读负载和回读电源。单独运行 `-CSharpOnly` 也通过四个场景。验证宿主没有加载示例驱动、测试过程、Roslyn 或 Jint。原始验证输出不随 Git 保存。

**原型试验未覆盖**　该试验由 PowerShell 调用编译器，不经过 Studio UI、正式运行包、Runner 或 Headless。实验只支持固定扫描步骤和两条万用表查询。Python 验证的是同一通信协议下的替代驱动，未验证 Python 静态检查或通用过程脚本。未执行实物设备、跨架构、驱动现场授权或操作系统沙箱验收。
