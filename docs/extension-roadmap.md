# 测试扩展实施计划

按依赖组合交付。先验证软件仿真，真实设备、现场保护和外部系统单独验收。

| 阶段 | 实施内容 | 验收场景 |
| --- | --- | --- |
| E1 | 复用 .atelib 锁定可视化方法、依赖、调用版本 | 跨工程引用，升级评审，拒绝篡改，旧包独立运行 |
| E2 | 工具箱接入有版本的组件和托管算法 | 插入、绑定、调用、归档，清理阶段不可用 |
| E3 | 明确分段租约边界 | 两站轮用、整组申请、取消、在途退场及故障隔离 |
| E4 | 通过 TestValue 传递结构化数据 | 快照不可变、敏感值脱敏、类型冲突原子回滚 |
| E5 | 环境服务初始化、故障和关闭时序 | 初始化失败逆序回收，关闭只执行一次 |
| E6 | 多流程入口及参数化方法编排 | 工程切换、独立调用身份、发布冻结入口 |
| E7 | 汇总组件、工具、设备和宿主依赖 | 明确未授权与缺失，枚举不执行算法 |
| E8 | 受限的独立通道及父设备故障语义 | 同通道排队，不同通道隔离，整机故障传播 |
| E9 | 已提交结果的独立交付 | 幂等重试，保留原运行身份及判定 |
| E10 | 领域工程入口 | 从库创建工程，验证模板和依赖，宿主控制激活 |

SimpleSharp 维护通用值、租约和执行契约。ATE 维护库文件、编辑、部署、工位和交付。既有工程默认行为保持不变，新特性按需启用。

## 版本与职责

Visual/7 工程继续按原格式发布。引用方法库、启用分段模式、声明结构化变量、在分组中调用测试项或保留多个入口时，工程和运行包使用 Visual/8，要求相应的 Reader。安装库不会修改已发布包。Studio 负责选定入口，运行包冻结整个工程，Runner 只执行当前入口。旧包、同一个工程的其它入口和其它库版本均不会被自动替换。

## 在 Studio 中操作

1. 在「测试项库」选择工程内方法，输入库标识及正整数版本，点「导出方法库」。在另一工程中选择「引用方法或工具库」，进入「管理工程引用」，选中库并引用方法。引用方法保留来源，复制为本地方法后可以独立修改。环境读写声明、设备角色、方法参数和规格须由目标工程满足。方法 ID 在同一工程内唯一。
2. 在「工程引用」选择升级文件，核对方法参数、局部变量、外部读写、正文、清理以及受影响的流程。相同库版本不接受另一份摘要。确认升级后所有入口同步更新引用版本，任何定义或绑定不匹配都会拒绝本次替换。可通过撤销恢复。锁定方法随工程及发布包保存。
3. 「测试流程」和「测试项库 → 测试步骤」均可插入公开组件工具。工具使用既有 `ComponentDefinition`、`IAteExtension` 和 `TestStepRegistration`。填写当前范围内的步骤编号、`编号.输出`、固定 TestValue JSON 或 `@表名`。只允许使用已核准的运行模块。故障和清理仍限于专用动作。检查单需要对应的检测方案。
4. 先在「流程名称」填写新名字，再点「复制为新入口」。可保留至多 16 个入口，所有入口共享测试项和环境。用「按参数表调用」选方法，每行一个 JSON 对象，如 `{"current":"0.1"}`。值写表达式，空对象采用默认值。生成 1 至 64 组有独立调用编号的调用。可再次调用同阶段前面的顶层分组。组内不能递归，测试项内部仍禁止嵌套调用及并行。
5. 「扩展与依赖」列出当前宿主可见的库快照、可选桌面模块、工具、方法、驱动授权和运行算法。检查时不实例化算法、不连接设备。另一个宿主应在当地重新核对。缺少必需算法时运行包可能在打开阶段就被拒绝。
6. 「导出当前入口模板」适用于本地方法、默认产品与操作设置、普通模拟仪器。模板包含当前流程、环境、方法、设备、规格、超时和故障工位，不携带安装权限、工位接线、其它入口及自定义报告布局。导出前检查参数、日志和默认值。引用库后可选择「应用领域工程模板」，支持撤销。精确匹配的 Studio Designer 可实现 `IDomainDesigner.Workspace`，集中编辑该库各实例的固定参数。谐波模块提供最高阶次编辑示例。提交前重新检查项目摘要、范围、端口、单位及视图。运行器无需加载工作区。

## 数据和服务

| 声明类型 | 示例 | 使用边界 |
|---|---|---|
| array | `[0.1,0.5,1]`，用 `I.points.at0` 取第一个值 | 同单位有限数值，至多 1024 项 |
| record | `{"high":5,"low":4}`，用 `G.limits.high` 读字段 | 扁平无单位数值记录，至多 256 个字段 |
| artifact | `N.capture` | 本次运行已归档的采集引用，可作为测试项输出，不能写入全局 |

数组和记录字面量最多 4096 字符，按整体写入或比较替换。字段和索引缺失在取值时报告错误。变量快照显示数量，敏感值隐藏。表格仍走组件端口与记录表。宿主使用 `RunPackage.WithEnvironmentServices` 绑定可信服务工厂，每次环境打开时按顺序创建，故障回调可能并发，结束时逆序释放。工厂失败也释放已创建实例。服务须自主限制回调时间，不能等待当前运行结束。绑定后的包由调用方释放。工程文件不能自行安装或批准服务。

## 多工位分段策略

在「测试环境 → 设备与接线」启用「分段占用」，与仪表的单次操作或测试项占用一起应用。将若干设备动作放进同一测试项即可组成一个有明确退出边界的测量段。环境先申请整程及固定共享资源，再整组申请本次短期资源。相同物理资源不能跨两种范围，组也不能横跨两层。一个长时间供电的公共模拟源可以保持输出，同时两站先后使用一张表。在等待中取消不执行其他站的清理。

分段模式要求所有扩展角色都具备短时占用能力。逐次扩展仪表与项级整组占用不能混用，分段时禁止并行分支。含多个扩展角色的工程可在「设备与接线」一次切换全部扩展角色的范围。修改后重新校验整个工程。恢复整程占用前，先将工位配置中的独立通道改为整机独占，或卸载该配置。

### 设备能力声明

[DeviceLeaseCapabilities](../src/Ate.DeviceSdk/DeviceLeaseCapabilities.cs) 声明允许的占用范围、只读方法、独立通道数及可选的寄存器恢复方案。通道数 0 表示只允许整机分时。宿主串行派发同一物理仪器的通信。只读设备确认读取完成后交接，有状态设备须按项整机占用并完成恢复回读。工程不能自行对扩展角色执行 reset。

| 核准的内置仿真驱动 | 动作 | 使用范围 | 工位接线 |
| --- | --- | --- | --- |
| 直流万用表 | measureVoltage、measureCurrent | 单次操作或测试项 | 整机或两个独立模拟通道 |
| UART 温度探头 | readTemperature | 单次操作或测试项 | 仅整机 |
| 直流电压源（JavaScript、C#） | 设置电压、开启、关闭、回读 | 测试项或项内占用块 | 仅整机 |
| 电子负载（JavaScript） | 设置电流、开启、关闭、回读 | 测试项或项内占用块 | 仅整机 |

[仿真宿主](../src/Ate.DeviceRuntime/Simulation/SimulationRuntime.cs) 按完整驱动内容核准。工程校验核对接口、动作和范围，工位绑定时按实际连接、型号和容量复查。修改脚本再计算摘要不会继承原授权。驱动的运行授权独立检查。其他驱动继续整程独占，工程、接线文件和第三方包不能自行授予分时权限。Studio 的「扩展与依赖」和 Runner 的 `--capabilities` 显示工程默认连接的能力，实际接线以工位绑定为准。

测量未确认时，先隔离该物理仪器及其全部通道，再释放通信锁。分段模式可根据调用和设备角色定位故障。若缺少归属信息、清理记录不可靠或运行结果丢失，则保守隔离本站涉及的全部扩展设备。隔离持久化，其他工位不能重新连接故障设备。模拟 UART 校验错误和万用表响应格式错误均已验证，正常的另一台仪表保持可用。

### 自定义驱动分时和交接

符合条件的虚拟串口设备可以[随驱动包申请分时](custom-devices.md#申请分时并核准交接)。纯读设备可按操作或按项借用。含配置写入的设备必须整机按项借用。写入前按工位和资源代次登记恢复义务，最后一个持有者释放时，在清理阶段通过原串口写回初值并逐项回读。回读通过后才能交接设备和提交本次测试项输出。测试项取消时，恢复仍有独立的 5 秒预算。开始恢复、回读结果和代次写入环境事件记录。

软件验收使用可调量程采集盒。两站各调用两次，每次量程从 10 V 调到 3 V，交接恢复至 10 V。排队时取消已写入配置的持有者，回读确认在后继工位取得资源之前。模拟仪器应答写入却未实际复原时，回读失败，输出未提交，下一站被阻止接手，重启前后的未确认占用须复核。验证限虚拟 UART。

### 双工位分时示例

在 Studio 选择「产品模板 → 温度与电压 · 分时采集」，发布后在 Runner 导入[双工位接线](../examples/stations/sensors-2.atestations)。A、B 共用一支温度探头，各自使用万用表 CH1、CH2。默认按测试项整组申请，改为按操作分时后每次读完即交还。温度判据为 20 至 30 °C，模拟读数为 23.5 °C，电压单独记录。两站应通过，正常结束无待复核占用。

在仓库根目录构建 Release 后，可用空的验证数据目录复现。

```powershell
$studio = "build/managed/bin/Ate.Studio/release/Ate.Studio.dll"
$runner = "build/managed/bin/Ate.Runner.Headless/release/Ate.Runner.Headless.dll"
$work = "build/validation/sensors-example"
New-Item -Path $work -ItemType Directory
dotnet $studio --create-sensors-example "$work/sensors.atevis"
$package = dotnet $studio --publish-visual "$work/sensors.atevis" "$work/packages"
dotnet $runner --capabilities $package | ConvertFrom-Json
dotnet $runner --stations examples/stations/sensors-2.atestations --run $package "$work/run" A1 B1
dotnet $runner --resource-holds "$work/run"
```

### 设备占用块与跨批次会话

在「产品模板 → 上电与关断 · 设备占用块」打开示例，或用 `--create-output-example` 生成工程。发布后导入[双工位接线](../examples/stations/output-blocks-2.atestations)。A、B 独立启动，共用电源 PS、负载 LD、万用表 VM。选择「测试项库 → 测试步骤 → 设备占用块…」，每行填写块编号、首步编号、末步编号。示例中的两个范围为

```text
power setV read
check supplyOff zero
```

1. 第一块整组取得三台仪器。设定 5 V、1 A 并开启输出，万用表记录工作点。宿主在设备动作前登记恢复义务，退出块时关闭输出、回读状态、将设定清零并复核。
2. 判定步骤 `judge` 仍可读取 `read`。此时已交还仪器，另一工位可以接手。第二块重新取得三台仪器，读取电源和负载状态，再测量电压，块外核对 0 V。测试项的返回值保留首次测量值。
3. 若要连续持有，把两行替换为 `cycleBlock setV zero`。这会改变电路行为，原来的第二次读数可能仍有电压。要保持原判据，须在测量前加入显式关断动作。清空范围恢复原测试项策略。静态检查只验证结构和绑定，不能保证修改后的测量通过。

仅支持本地测试项内互不重叠的连续顶层范围。循环或分组要完整选入，范围结束步填最后一个子步骤。每块至少有一个按测试项占用的具名设备。启用后，所有短时设备操作均须放入块内。按调用点映射后的角色和资源组一起申请。同一模拟电路的电源、负载与万用表须在同一范围。禁止嵌套占用块、分组调用和项尾设备动作，局部清理仍可记录日志。库方法先复制为本地定义。修改会影响引用该定义的所有入口。

同一已绑定运行包的活动分段环境按物理资源复用[通信会话](../src/Ate.DeviceRuntime/Simulation/EnvironmentDevices.cs)。首次连接时创建，每批重新核验授权，交还后仍保持连接。同台仪器的通信串行执行，安全检查等待在用输出完成交接。环境关闭时释放会话。重开运行包、重新绑定接线、另起进程或独立的 Studio 试跑均创建新环境。非分段模式沿用原来的会话生命周期。环境事件记录建立、复用、关断回读及关闭。

Windows 软件复验使用 Release 构建，在仓库根目录运行

```powershell
$checks = "build/managed/bin/Ate.Checks/release/Ate.Checks.exe"
& $checks --output-blocks
& $checks --device-handover
& $checks --program-ui
```

验证覆盖提前交接、不同批次的通信身份、取消后复用、关闭后重建、自定义偏置源、关断失败隔离和复核，以及 Studio 离屏编辑发布与两种 Runner。原始验证数据不随仓库保存。仿真结论不涵盖实机、现场接线、跨进程共享和急停。

## 可复现的交付

在仓库根目录执行，先将三个应用构建为 Release。命令使用空的验证数据子目录。重跑前应核对并清理本轮生成的测试数据，保留其他工程及缓存。

```powershell
dotnet build Ate.slnx -c Release
$studio = "build/managed/bin/Ate.Studio/release/Ate.Studio.dll"
$runner = "build/managed/bin/Ate.Runner.Headless/release/Ate.Runner.Headless.dll"
$work = "build/validation/program-example"
New-Item $work -ItemType Directory
dotnet $studio --create-program-example "$work/demo.atevis"
dotnet $studio --export-program-library "$work/demo.atevis" power.basic 1 "$work/power.atelib"
python tools/deploy.py pack-domain "$work/power.atelib" "$work/power.atedomain"
dotnet $studio --create-domain-project "$work/power.atelib" NewProduct "$work/product.atevis"
$package = dotnet $studio --publish-visual "$work/product.atevis" "$work/packages"
dotnet $runner --capabilities $package
dotnet $runner --run $package "$work/run" A1 B2 C3 D4
```

示例有意令 D 站超限，四个工位都完成执行，进程退出码为 1。用运行目录下的批次标识及报告 Result.StationRunId 替换下列两个占位符。

```powershell
dotnet $runner --deliver-json "$work/run" "<batch-id>" "<run-id>" "$work/summary"
```

`ResultDelivery` 重新读取原归档并核验证据。目标实现 `IResultDestination`，以稳定目标身份和原运行身份生成幂等键。接收方须按该键去重，以便处理对端已写入但本地未收到回执的情形。成功写入本地回执后重复请求返回原凭据。失败可重试，交付不重新提交测试。内置目标只输出 JSON 摘要，真实 MES、凭据、自动重试队列和外部网络均需单独配置或实现。

## 复验与未覆盖项

在 Windows 的 Release 配置复验。先构建解决方案，使用本机登记的构建环境。部署专项会在忽略的验证目录下创建一次性本地安装并自行清理。

```powershell
dotnet build Ate.slnx -c Release
$checks = "build/managed/bin/Ate.Checks/release/Ate.Checks.dll"
foreach ($flag in "--extensions-program","--device-handover","--test-program","--program-ui","--library-ui","--components","--visual","--device-project","--custom-devices","--driver-series") {
    dotnet $checks $flag
    if ($LASTEXITCODE) { throw $flag }
}
foreach ($app in "Ate.Studio","Ate.Runner","Ate.Runner.Headless") {
    dotnet publish "src/$app" -c Release -r win-x64 --self-contained false
}
python tools/validation/check-domains.py --checks $checks
```

扩展专项覆盖方法库篡改、所有入口升级、离线执行、重复分组、数据透传、服务初始化回滚、混合资源、等待取消、模拟通道和幂等交付。部署专项通过三个宿主安装与回滚、方法模板生成、四工位预期判定、谐波工作区编辑撤销及缺失依赖拒绝。原始日志和运行产物不随仓库保存。桌面检查使用离屏软件渲染。

继续演进的范围包括可注册全新文档和运行包格式的宿主、需要独立授权的外部业务工具、任意驱动分段与实机通道能力。当前领域工作区由 Studio 托管，复用 Visual 编辑、撤销及发布，工具运行使用已安装算法和工程内组件。工程不会指定任意本机程序集路径。
