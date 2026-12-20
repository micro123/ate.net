# 在 Studio 中编写和交付 C# 仿真工程

当前支持 C# 12、.NET 10、DC/1 直流仿真台架。Studio 编辑源码、根据台架生成接口、编译、调试并发布。Runner 和 Runner.Headless 各自使用随包冻结的程序集。两个执行端均不需要 Studio、Roslyn、工程目录、发布目录或外部编译命令。

同一测试过程如何切换 C# 和 Python 万用表驱动，见[强类型驱动设计与独立验证](managed-scripting-design.md#独立验证)。Python 驱动仅在独立仿真示例中使用，Studio 和 Runner 均不依赖该示例。

**仅使用可信源码和可信包。** 每个工位都有独立的本地工作进程，权限与当前用户相同。仿真 API、引用限制和静态检查用于发现工程错误，进程隔离不能代替操作系统沙箱。包中保留明文源码、设备配置和调试符号，SHA-256 只校验一致性，无法确认发布者身份。请勿放入凭证或真实设备地址。当前只提供本地软件仿真，不开放远程传入 C# 包、实物控制或现场授权。

## 第一次使用

1. 从 Studio「文件 → 打开 C# 仿真工程」或 `Ate.Studio.exe --managed` 进入。第一次在仿真数据根目录的 `projects/ManagedSweep/` 生成示例。另建工程时，在左侧输入新工程名，再点「新建 C#」。重开时输入原名并点「打开」。可用 `--data-root <studio-data> --managed` 指定单独的数据根，将占位符换为自己的目录。
2. 在 `LoadSweep.cs` 按 F6。「输出」先显示编译结果、耗时和三个模块。选中一行按 Enter 或点「打开源码」，可以查看对应代码。点「详细日志」查看编译器、工程与依赖摘要，Ctrl+A 和 Ctrl+C 可复制，Esc 返回。改动源码后需重新编译。
3. 在 `var voltage = await …` 所在行按 F9，打开「断点与监视」，给该行设置条件 `point.Value == 0.5`，添加监视 `point.Value * 2`，按 F5。中间负载点停下时监视应为 1。F11 步入万用表驱动，Shift+F11 跳出，F10 步过，F5 继续，Shift+F5 停止。
4. Ctrl+F5 运行当前草稿。输出表按扫描点列出电压、电流、功率、限值和判定。选中一行可查看该点规格。默认电压为 4.990、4.975、4.960 V。把序列最后一步的参数由 1 改为 2，电压降至 4.930 V，低于 4.950 V 下限。该件应超限，功率为 9.860 W。
5. Ctrl+S 保存全部文件，点「发布」再「导出运行包」。在独立 Runner 打开 `.atepkg` 后另行输入工件编号并启动。修改已发布工程不会改变原包。回退开发版本时从「历史版本」载入旧版草稿，再保存并发布新版本。运行中的工位保持已载入的版本。

### 用故障包练习复核

在仓库根目录用 Release 构建测试程序，执行以下命令。省略 `--capture` 可跳过截图。加 `--sample` 会保留本次练习用的冻结包，已有同名文件时只接受标识相同的包。

```powershell
dotnet run --project tests/Ate.Checks -c Release --no-build -- --runner-review --capture --sample
```

用独立 Runner 打开 `build/validation/MySweep-v2.atepkg`。扫码页显示 0、0.5、1 A 三个负载点、电压范围和 C、D 两站的仿真设置。点「配置详情」可核对台架接线与序列。依次输入 `CS-2-A`、`CS-2-B`、`CS-2-C`、`CS-2-D`。按回车跳到下一格，最后一格回车不会启动测试。点「启动四工位」后，顶部应显示 2 件合格、1 件超限、1 件异常。

- C 工位模拟工装未就位，执行在测量前中断。第一行只有诊断，实测值和规格均以「—」表示。
- D 工位在 0 A 时测得 4.74 V，比 4.95 V 下限低 0.21 V。选中该行，点「数值监视」核对同一件的数据。返回操作台后，点 D 工位或在明细表中选中该行按 Enter，查看该件的电压、电流、功率。
- 点「全部工位」后，整批有 21 条测量和 1 条诊断。点「只看问题」只留下 C、D 的两行。点「整批记录」可复制执行文字，按 Esc 返回。点「下一批」后，旧编号、明细和筛选一并清空。

这个练习使用默认操作台，无须额外签收。带签收步骤的工程见[四类产品复核示例](virtual-products.md#在操作台复核这一批)。

### 工程结构

| 文件 | 用途 |
| --- | --- |
| `ate.csharp.json` | 项目格式 `ATE.NET/CSharpProject/1`。Studio 与 Runner 保存的源码快照使用同一标记 |
| [Meter.cs](../src/Ate.Studio/Scripts/Example/Meter.cs) | 公开无参类实现 `IMeterDriver`，通过 `IInstrument` 查询 `MEAS:VOLT?` 与 `MEAS:CURR?` |
| [TestItems.cs](../src/Ate.Studio/Scripts/Example/TestItems.cs) | 演示单位运算和按测试项名生成的 `CheckOutputAsync` |
| [LoadSweep.cs](../src/Ate.Studio/Scripts/Example/LoadSweep.cs) | 公开无参类实现 `IProcedure`，由宿主传入工位、序列号、标称值、已启用的扫描点和取消令牌 |
| `lab.json` | 产品模型、角色及路由、共享测试项、规格、步骤、故障与可选操作台 |
| `ate.files.json` | 通过「模块」添加的源文件清单。仅编译登记的文件。`drivers/` 下的 .cs 文件并入驱动，其他 .cs 文件并入测试过程 |

每个编译目标恰好一个有效入口。每个源文件上限 64 KiB，附加文件最多 48 个、合计 384 KiB。驱动和过程分别引用生成的 SDK，不能直接引用对方的实现。更换相同契约的万用表实现，过程 DLL 和 PDB 可保持字节一致。现有 [JavaScript 工程](scripting.md) 继续使用原来的标记、文件、插件和运行包格式。两种工程各自保存，不能在同一工程混用入口。

### 设备 SDK 和编辑器

「仪器 → 配置仪器」可更新已有角色、通道与资源。「查看设备 SDK」打开只读 `BenchSdk.g.cs`。生成器读取三种驱动 `supply`、`load`、`meter` 及测试项定义。电压源、电子负载和万用表各一台。改变角色名会更新可访问的接口成员。比如万用表角色 `line-dmm` 对应 `bench.Line_dmm.MeasureVoltageAsync(token)`。生成名重复、单位错误或缺失设备会阻止编译。扫描参数为 A，测试项限值为 V。电源允许 0–30 V，负载允许 0–5 A，工作量程还受测试项范围约束。电流判定使用设定值 ±0.01 A，功率限值由电压上下限乘以实测电流得到。

```csharp
await bench.Load.SetLoadAsync(point, token);
var voltage = await bench.Meter.MeasureVoltageAsync(token);
var current = await bench.Meter.MeasureCurrentAsync(token);
Watts power = voltage * current;
bool passed = await bench.CheckOutputAsync(voltage, current, power, token);
```

[编辑器](../src/Ate.Studio/ScriptEditor.cs) 使用 `SimpleSharp.Gui.CodeEditor`，保留选择、输入法和撤销。控件按文档版本接收补全、语义着色和诊断范围，暂停时标出当前执行行。Studio 继续按工程格式限制单个源码文件的 UTF-8 字节数，通用控件的[大文件模式](simplesharp-integration.md)可独立使用。[着色逻辑](../src/Ate.Studio/SourceSyntax.cs) 用 Roslyn 的 `SyntaxFactory.ParseTokens` 提取 C# 词元和注释，缓存每段文字的起止位置和颜色类别。标识符紧跟左括号时按方法着色，点号后的普通成员用另一种颜色。滚动时只绘制可见行。输入法组字时由原控件显示文本。颜色只用于阅读，不能据此判断类型和调用是否正确。

补全、签名和定义定位使用[语义模型](../src/Ate.Studio/Managed/ManagedCompiler.cs)。Ctrl+Space 补全，Ctrl+Shift+Space 显示光标所在符号的签名，F12 跳到工程或 SDK 定义。修改后延时约 450 ms 做全工程静态检查，丢弃旧草稿的回调。F6 额外生成并验证 DLL 和 Portable PDB。错误列表支持选中后按 Enter 或点击「定位源码」。把 `bench.Nominal` 改成 `new Amperes(5)` 可以复现 CS1503。即使处于本次仿真走不到的分支，类型错误也会阻止构建。检查还覆盖遗漏 await、常见并发调用和可以静态判断的常量越界。

调试时仅对本次调试编译插入源码探针，正式包不包含探针。断点应落在可执行语句首行，支持最多 64 个断点、16 个监视。若看到 ATE1008，请在错误列表按 Enter 返回原文件，按 F9 取消该断点，再到可执行行重新设置。监视和条件支持工作台表达式、标量和单位值的 `.Value`，不执行任意 C# 表达式。支持常见语句、块和表达式体方法的源码级单步，当前帧最多显示 32 个可读取的标量，调用栈显示最近 12 层。暂不提供完整 CLR 调试、任意对象求值、任意 NuGet 包、通用仪器驱动生成、跨语言调试或 Python 正式部署。

## 执行、取消和追溯

- [编译器](../src/Ate.Studio/Managed/ManagedCompiler.cs) 通过 `SimpleSharp.Scripting.CSharp` 创建语义快照并生成程序集，使用内置 Roslyn 5.6.0 和随 Studio 嵌入的四个 .NET 10 引用程序集。固定 C# 12，启用确定性、溢出检查、可空性检查并将编译警告视为错误。不会执行工程自带的 MSBuild 目标、分析器和代码生成器。保存、编译、试跑和发布分别使用明确的源码快照。存在未保存修改、外部变化或编译失败时不能把旧程序集作为当前版本导出。
- 包格式为 `ATE.NET/ManagedSimulation/1`，上限 5,000,000 字节。包含源码、实验台、SDK 源码、契约版本、编译器和框架标识、引用摘要、三个 DLL 以及配对 PDB。旧版 Runner 按未知格式拒绝。装载时先核对完整包、源文件、绑定、程序集与符号配对、入口和依赖元数据。只在启动后由独立工作进程加载用户程序集，打开包或读取历史不会执行工程代码。
- [工位过程](../src/Ate.Engine/Managed/ManagedSequence.cs) 复用 TestEngineHost。宿主维护仿真状态、顺序、租约、限值和证据。负载须与启用的扫描点一致，提交值应与宿主观察到的电压、电流及乘积相符。超限后允许提前结束，合格时漏测、伪造读数或多测均报错。每点最多 32 次协议请求。工位间不共享驱动实例。
- 先登记清理，再施加激励。常规工作进程每次交互上限 8 秒，调试暂停单独计时。中断时关闭工作进程输入通道，触发取消令牌，超过 250 ms 仍未退出则终止工作进程。宿主独立关闭负载和电源，回读输入、输出状态。完成、超限、异常和取消均检查清理证据。运行记录保留源码及编译输出摘要，正式包另有整包标识。浏览历史时校验快照和已交付报告。
- 界面调试和命令行仅面向本地可信仿真。未启用远程包上传、远程单站调试或通用 CLR 附加调试。原四类虚拟产品仍使用原有工程，本次新增 C# 示例单独验收。

## 命令行与复验

下列命令在 Windows 仓库根执行，使用 [构建与部署](../README.md#构建与部署) 的默认发布目录。若自定义发布根，请替换 `$pub`。示例创建路径需为空，发布使用新包名，不覆盖同名文件。Windows 图形宿主的命令行通过管道等待执行完毕。

```powershell
$pub = 'build/managed/publish'
$studio = "$pub/Ate.Studio/release_win-x64/Ate.Studio.exe"
$runner = "$pub/Ate.Runner/release/Ate.Runner.exe"
$work = 'build/validation/managed'
New-Item -ItemType Directory -Force $work | Out-Null
& $studio --create-managed "$work/Sweep" | Out-Host
& $studio --check-managed "$work/Sweep" | Out-Host
& $studio --publish-managed "$work/Sweep" 1 "$work/Sweep-v1.atepkg" | Out-Host
& $runner --run "$work/Sweep-v1.atepkg" "$work/history" CS-A CS-B CS-C CS-D | Out-Host
```

可将最后一条命令的可执行文件换成 `Ate.Runner.Headless.exe`，使用独立数据目录。默认四工位整批，`--run` 返回 0 表示全部合格，1 表示存在超限，2 表示装载或参数错误，3 表示执行或证据未完整。含人工逐项确认或签收的操作台请使用 Runner 窗口或会话模式。

```powershell
dotnet build tests/Ate.Checks -c Release
dotnet run --project tests/Ate.Checks -c Release --no-build -- --managed --capture
dotnet publish src/Ate.Studio -c Release -r win-x64 --self-contained false
dotnet publish src/Ate.Runner -c Release
dotnet publish src/Ate.Runner.Headless -c Release -r win-x64 --self-contained false
$version = "$(git rev-parse --short HEAD)-local"
python3 -B tools/deploy.py pack --version $version --check-revision
python3 -B tools/deploy.py pack --app Ate.Runner.Headless --rid win-x64 --version $version --check-revision
$archives = (Get-ChildItem build/managed/publish -Filter 'Ate.*-win-x64.zip').FullName
python3 -B tools/validation/check-hosts.py --managed --device-system @archives
```

## 本轮软件验收

Windows x64、.NET 10.0.15，发布基线 `8ed4c29-local`，包含本轮工作区改动。Studio 和 Runner 窗口使用 SimpleSharp 离屏软件渲染。图形操作与独立进程执行分别验收。原始记录、运行包和截图未随仓库保存。

| 场景 | 实测结果 |
| --- | --- |
| Studio 1920×1080、1280×720 | 编译概览和日志切换、跨文件诊断、语义补全、签名和定义定位、生成接口更新、断点和局部值、保存、导出、回退与重开通过。窄窗把过程入口移到公共库，选中编译结果按 Enter 能直达入口声明 |
| 编译与装载 | 两次编译 DLL 与 PDB 相同。相同版本重复导出逐字节一致。错误分支、单位、遗漏等待、入口、引用和版本不匹配、符号错配、过期草稿均有拒绝检查 |
| 调试与源码位置 | 无效断点可回到原文件与行号。表达式体方法抛出异常时，正常执行和调试均指向同一行。在驱动构造期间调用的局部函数内命中断点，监视参数值为 5 |
| 本地执行 | 合格、2 A 超限、故障注入、工装未就位、错误命令、伪造测量、漏测、超时、暂停取消、取消后恢复及历史快照改动均验证 |
| Runner 1280×720 | 移走作者工作区，装载后移走包文件。扫码不启动，执行时拒绝换版。故障版 A、B 合格，C 工装未就位，D 超限。换件并回退首版后四站合格。8 份报告逐件核对版本、整包标识、编译摘要和判定 |
| 独立安装 | 临时安装三个独立 ZIP。从 PATH 移除开发命令后由 Studio 创建并发布，移走工程后，Runner 和 Headless 各执行两版四工位。16 份报告逐一核对 9 个数值和 14 次设备操作，包含 4 次清理操作。破损包在创建运行目录前被拒绝 |
| 验收边界 | 开发机已有 .NET SDK。未在全新无 SDK 的系统、Linux、其他架构、真实硬件或生产环境验收。未执行长测 |

两组第二版使用不同的仿真输入。窗口测试在 C、D 工位注入不同故障，独立安装测试将四站的末点都改为 2 A。各组报告单独计数。原有四类虚拟产品另见 [M13–M28 复验](goal.md#接入-c-后的兼容性复验)。
