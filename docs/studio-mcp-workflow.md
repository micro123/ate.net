# Studio MCP 流程编排与试跑

从标准文档出发、需要先审核多条流程时，使用独立的[工作流工具和领域模板](workflow-tools.md)。本页介绍已打开工程的编辑与仿真授权。

## 选择共享范围

在 Studio 中新建空白工程或载入负载扫描示例，打开「视图 → Agent 协作…」。选「允许编排流程，仅静态检查」或「允许编排、申请试跑并查看试跑明细」。前者不开放试跑和证据工具。原有只读、固定限值提案和只返回仿真判定的入口继续保留。编排授权额外共享全部步骤标题，适用于未绑定型号规格、无禁用步骤的内置仿真工程。含脚本、设备、外部库、专用页面或实测记录的工程不在范围内。

选择[启用本机 HTTP](studio-mcp-http.md)，按面板给出的地址和本次令牌连接。也可以让客户端以构建输出中的 `Ate.Studio.Mcp` 为 stdio 命令，参数用 `--instance <实例号> --wait-for-approval`，将占位符替换为当前窗口显示的值。两种方式使用相同工具，每次共享最长 15 分钟。回到原窗口批准连接，刷新客户端工具清单。客户端可能向外部模型提交获准的内容。

## 测试程序的资源与占用块

在 Studio 打开[上电与关断示例](extension-roadmap.md#设备占用块与跨批次会话)，进入「视图 → Agent 协作…」。选择「只读资源与占用块」，或在已经启用分段的程序中选择「允许设备占用块提案」。按上节方式连接 stdio 或带令牌的本机 HTTP，批准连接后刷新工具。开发模式的工作流授权不包含这两项权限。

| 调用 | 参数与结果 |
|---|---|
| `ate_context` | 确认 `document` 为 `resources`，保存本次 `version` 并检查 `actions` |
| `ate_program_resources` | 传 `version` 查看分段开关、显式资源规则、扩展角色、驱动支持的范围与独立通道数、恢复方法、输出控制及测试项编号。`authorizedInStudio` 仅反映当前 Studio 对该角色的本机授权，Runner 和实际接线另行检查 |
| `ate_program_resources` | 加 `item` 查看有序步骤、角色、方法、当前入口调用映射、其他入口调用数及现有 `ranges`。可加 `proposal` 查看待审候选 |
| `ate_check` | 传 `version`，可加 `proposal`。检查结构、展开和依赖，返回 `executed=false` |
| `ate_device_blocks_propose` | 仅提案授权可用。指定本地测试项和完整范围清单，先验证候选，再交给本机审阅 |
| `ate_proposal` | 仅提案授权可用。传 `operation` 查看状态 |

例如要把第一次交接延后到工作点判定之后，先查看 `Cycle` 的当前步骤，再提交以下参数。将 `<version>` 换成本次版本。

```json
{
  "version": "<version>",
  "operation": "power_review_1",
  "item": "Cycle",
  "ranges": "power setV judge\ncheck supplyOff zero"
}
```

每行依次为块编号、首步编号和末步编号。提交的内容替换该测试项的全部范围，空字符串恢复原测试项策略。范围最长 4096 字符。不能漏掉短时设备、拆分控制结构、重叠或修改锁定的库方法。相同操作号和内容重试返回已有状态，同号不同内容返回 `OPERATION_CONFLICT`。

收到 `LOCAL_REVIEW_REQUIRED` 后，用 `proposal=power_review_1` 复查候选和静态检查结果。在 Studio 核对所有调用受到的影响、退出时刻和关断要求，选择「应用整组」或「拒绝提案」。应用后重新共享以取得新版本。该权限不提供脚本、参数值、测量记录或工位连接，不允许修改授权、接线或资源策略，也不能执行设备操作、试跑或发布。

Windows Release 复验在仓库根目录执行以下命令。stdio 与本机 HTTP 均覆盖权限隔离、候选读取、缺失范围拒绝、幂等重试及本机应用。原始数据不随仓库保存。

```powershell
$bin = "build/managed/bin"
$checks = "$bin/Ate.Checks/release/Ate.Checks.exe"
& $checks --studio-mcp "$bin/Ate.Studio.Mcp/release/Ate.Studio.Mcp.dll"
& $checks --studio-mcp-http "$bin/Ate.Studio.Mcp.Http/release/Ate.Studio.Mcp.Http.exe"
```

## 从空白工程提交第一份候选

先调用 `ate_context`，取得 `version` 并核对 `flowEdits` 与 `trialEvidence`。用此版本调用 `ate_catalog` 读取节点及其参数、工位和限制，用 `ate_read` 核对现有工程。以下是 `ate_test_propose` 的工具参数。将 `<version>` 替换为本次连接返回的版本。

```json
{
  "version": "<version>",
  "operation": "sweep",
  "reason": "测量三个负载点，遇到超限时退出扫描",
  "actions": [
    {"op":"insert","node":"amps","kind":"Sweep","title":"负载扫描","parent":"","after":"","unit":"A","points":[0,0.5,1]},
    {"op":"insert","node":"load","kind":"Load","title":"设置负载","parent":"amps","after":"","input":"amps"},
    {"op":"insert","node":"meter","kind":"Read","title":"读取电压","parent":"amps","after":"load"},
    {"op":"insert","node":"test","kind":"Check","title":"电压判定","parent":"amps","after":"meter","input":"meter","unit":"V","low":4.95,"high":5.05},
    {"op":"insert","node":"branch","kind":"IfFail","title":"超限时","parent":"amps","after":"test","input":"test"},
    {"op":"insert","node":"leave","kind":"Break","title":"结束扫描","parent":"branch","after":""}
  ]
}
```

- 每次提案 1 至 32 个顺序动作，工程至多 128 个节点，展开后至多 1000 步。每个节点的 ID 由 1 至 48 个英文字母、数字或下划线组成。一次请求内禁止删除后重用 ID。
- `insert` 和 `move` 均须给出目标父项 `parent` 与前一同级项 `after`。空字符串分别表示根和首位。`move` 和 `remove` 连带整棵子树。`update` 按 ID 变更参数或连接，禁止替换节点类型。重新连接后检查作用域与单位，二元运算的单位自动推导。
- 同一提案可同时改线和删除旧来源。最终仍有悬空输入、参数错误、越界动作或不支持的步骤时整组拒绝。动作错误的 `action` 从 1 开始，0 表示整组检查。修订失败不覆盖原候选。
- 每个共享最多接纳 32 个普通操作号。重试使用同一操作号和相同内容，内容变化须使用新操作号。查询或取消不再消耗操作号。客户端无法批准、保存或发布。

## 查阅失败和修订

| 工具 | 参数 | 结果 |
| --- | --- | --- |
| `ate_check` 或 `ate_read` | `version`、`proposal="sweep"` | 核对待审候选。省略提案号即查看原工程 |
| `ate_simulate` | `version`、`operation="first"`、`proposal="sweep"`、`station="D"` | 在本机批准一次候选试跑，使用工程内置工位 |
| `ate_job` | `operation="first"` | 分别检查仿真执行状态、判定、证据完整性、失败与跳过计数 |
| `ate_evidence` | `version`、`operation="first"`、`offset=0`、`count=40` | 按展开位置读取，偏移从 0 开始，每页至多 40 步。用 `more` 判断是否还有下一页 |
| `ate_cancel` | `operation="first"` | 取消待审申请，或停止已启动作业。须等到终态，`STOPPING` 仍在退出 |

在默认仿真参数下，D 工位于 0.5 A 读到 4.920 V。仿真可正常结束并给出失败判定。1 A 点因跳转而未执行，显示 `Skipped`，读数为空。缺乏回执的计划位置显示 `NotRecorded`。步骤明细只属于原作业，不能凭提案号或其他授权读取。超时或异常退出无法确认时保留未知状态。

用新的操作号修订待审提案。以下示例增加诊断读数，同时保留原判据。

```json
{
  "version": "<version>",
  "operation": "with_report",
  "basedOn": "sweep",
  "reason": "超限退出前记录实际电压",
  "actions": [
    {"op":"insert","node":"record","kind":"Report","title":"超限电压","input":"meter","unit":"V","parent":"branch","after":""}
  ]
}
```

旧提案变为 `SUPERSEDED`。再次试跑要指定 `proposal="with_report"`、新作业号并重新确认。Studio 相对编辑器原工程列出全部变化，删除判定和放宽范围会显示警告。试跑不应用修改，工程师确认应用后，整组编辑可以一次撤销。不得依据仿真通过擅自放宽产品规格。

## 驱动开发

驱动窗口的「Agent 协作…」提供两个入口。补齐模式提供签名、服务说明和 `expected="absent"`。替换模式还会展示并共享指定方法原文，含注释和常量。请在批准前检查。将 `ate_read` 的 `expected` 原样传给 `ate_driver_propose`，连同版本、操作号、方法名和单个同步导出成员的源码，至多 4096 字符。仅支持可唯一定位的模板导出对象。其他方法及模块上下文留在本机。

万用表和[非标准行协议设备](custom-devices.md)支持对候选方法发起 `ate_driver_probe`。自定义方法的服务说明包含该动作的命令、字段范围、单位、精度或状态码。先在本机选好方法和实际输入，例如「设置频率」2000 Hz，再启动共享。每次申请单独审批，核对映射、实参、虚拟 UART 参数、故障模式（`none` 或 `late`）及超时（100 至 2000 ms）。试跑不会自动应用。[系列驱动](driver-families.md)仅共享所选型号和所选方法的有效约束，包括允许的数值档位。试选槽位只核对命令映射，不共享工程波形。编辑草稿、切换型号或切换方法后原授权失效。安装、启用驱动和更改类型定义仍由本机用户操作。

## 软件复验

在仓库根目录使用已有 Debug 输出和配套的 SimpleSharp 原生库。运行以下命令前将环境变量 `SIMPLESHARP_NATIVE_DIR` 设为本机原生库目录。

```powershell
dotnet build Ate.slnx -c Debug -m:4
dotnet build/managed/bin/Ate.Checks/debug/Ate.Checks.dll --studio-mcp build/managed/bin/Ate.Studio.Mcp/debug/Ate.Studio.Mcp.dll
```

检查使用 stdio 测试客户端、离屏 Studio 和独立仿真进程。覆盖空白工程编排、修订、分页、运行故障、取消、审批、撤销和单方法替换。未验收外部客户端安装、跨机连接、操作系统沙箱或真实仪器。原始验证输出不随仓库保存。
