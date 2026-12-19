# ATE.NET GUI 自动化接入设计评审

2026-12-18 · 初稿静态评审与修订复核。评审对象是[接入设计](gui-automation-integration-design.md)。源码基线为 ate.net `e6fb9d0` 和 SimpleSharp `18d14a12`。上游提案已完成的设计复核记录见 [SimpleSharp 评审](https://github.com/micro123/SimpleSharp/blob/ec99d44fdd47569ae9dd0253f43a6151b4445926/docs/reviews/gui-automation-test-studio-design-review.md)。

**审次说明**　首稿由起草方核对，允许先进行宿主接入和无设备合同验证。开放实际输入还要求目标协议能确认退场及迟到动作，宿主能确认中断后的提交和隔离。下方 A01 至 A08 保留早期基线判断，首轮实施与 Windows 示例记录了当时实际覆盖的场景。本轮独立设计评审的反例与处理见[第三轮记录](design-review-cycle.md#3-设备与-gui-自动化)。

## 本轮新增复验

按 `fa302f4` 和[当前入口表](gui-automation-integration-design.md#本轮核对范围)区分已有用例与后续要求。以下均为补充条件。原审次记录保留在后文。

| 关联编号 | 操作 | 必须观察到的结果 |
| --- | --- | --- |
| G1 · V04、V09 | 分别正常关闭预览、锁内转执行、预览中断、预览关闭后执行登记失败 | 预览无站票且有独立退场回执，保留上次执行证据。转执行时竞争者不能进入，重新审批核对并握手。仅有可核验的只读预览才允许按预览证据恢复，执行缺票或意图不明保持隔离。 |
| G2 · V02、V04 | A、B、C 同别名同策略版本。先只批 A，再逐项批准 A 和 B。切换主机角色、更改应用、窗口、端点、存储、策略身份、截图许可或允许操作 | B 只在明确获批后可替代 A，C 始终拒绝。配置漂移、旧批准格式及越权在接纳前零连接。实际握手失配时零输入并核对隔离。 |
| G3 · V05 | 逐项截断、删除一整条尾记录、用旧快照恢复整卷、回退两份记录、在两处提交各阶段断电和更换旧宿主 | 原登记最新提交无法核对时不得执行。普通恢复不能覆盖独立提交记录。可能同步回退两份记录的环境不满足部署条件，不能仅凭一致前链开放。分别在受支持 Windows 与 Linux 文件系统验收。 |
| G7 · V08 | 原报告无法交付，确认已安全交接后另存报告，再次打开原票。另测缺必需调用和已提交附件后来丢失 | 首次不完整返回 3，另存时零连接、原证据无写入。重开核对首次引擎值、调用覆盖、交付状态、原退出码及独立副本，下一次准入不受副本影响。漏调用不能补成通过，附件丢失继续隔离。 |
| G8 · V01、V03、V09 | 对照 Studio 直接打开、配套拾取、独立 GUI 运行、敏感输入和查询未决摘要 | 以 [Studio 入口](../src/Ate.Studio/Program.cs)、[登记回调](../src/Ate.Engine/StationSubmission.cs)及 [Runtime](../src/Ate.GuiAutomation.Runtime/EntryPoint.cs) 为准。未实现入口及平台矩阵不得以演示结果代验。 |

设备包切换、授权与不同等待点的取消另见[设备工程](device-project-design.md#工位等待与取消)的 G4 至 G6 复验要求。

## 首稿核对结果与修订

| 编号 | 触发条件和现状 | 设计修订 | 验收 |
| --- | --- | --- | --- |
| A01 P0 | 新格式进入旧包入口。`RunPackage` 对 Visual 以外的输入继续尝试脚本 envelope。桌面、一次性运行、远程包库和恢复均有直接读取点。 [RunPackage](../src/Ate.Engine/RunPackage.cs) · [PackageLibrary](../src/Ate.Runner.Core/PackageLibrary.cs) · [RunnerRecovery](../src/Ate.Runner.Core/RunnerRecovery.cs) | 先按根 `Format` 识别，GUI 只有明确的本地路径。所有入口复用同一份冻结字节，组件缺失、未知或畸形格式在脚本、仿真配置和目标连接前拒绝。 | V01、V02 |
| A02 P0 | 票据登记前入口暂停，或登记时磁盘写入失败。`77a13ad` 已保证先调用登记回调，再放行首个动作。TestEngine 的 `Before` 帧在步骤执行体外产生，当前 Visual 包的回归用例覆盖的是应用层调试事件。 [StationSubmission](../src/Ate.Engine/StationSubmission.cs) · [RunnerCoreChecks](../tests/Ate.Checks/RunnerCoreChecks.cs) · [TestRun](https://github.com/micro123/SimpleSharp/blob/18d14a12e3e2cd08e3d4646da1c0380e42acbe08/src/SimpleSharp.TestEngine/TestRun.cs#L593) | 用同一提交服务强制 GUI 的票号落盘回调。在关联完成前扣住对外运行句柄、调试帧和控制，同时让 attach 受首步屏障与取消门闩约束。区分取消先到和连接准入已获准。 | V03 |
| A03 P0 | 两个宿主使用不同数据根、不同端点别名或不同账户控制同一应用，或进程崩溃后由另一个宿主取得锁。现有 `RunnerInstance` 按运行目录互斥，Visual 按批次创建 TestDataStore。 [RunnerInstance](../src/Ate.Runner.Core/RunnerInstance.cs) · [VisualRun](../src/Ate.Engine/Visual/VisualRun.cs) | 用固定登记的目标和存储身份决定跨宿主锁与台账，保护端点的真实访问权限。预览也取得锁并保留退场义务。换安装、别名或输出路径无法解除隔离。 | V04、V06 |
| A04 P0 | 写入接纳或结果记录时崩溃，尤其是文件内容 Flush 成功、文件移动或目录项未确认时。`Durable.Bytes` 当前在写临时文件后移动，尚无此场景的目标台账验收。 [Durable](../src/Ate.Runner.Core/RunnerInstance.cs) | 分别确定快照、引用和最终 `Clean` 的持久点。目标须在连接前持久接纳，无法确认尾部、引用或写入结果时保持 Hold。在实际平台验证持久语义后再启用输入。 | V05 |
| A05 P0 | 点击已发送后收到合法 Timeout、断流或取消，回调较晚生效。包可重新读取、连接可重建，均不足以确定原动作效果。 [上游输入退场与迟到动作](https://github.com/micro123/SimpleSharp/blob/ec99d44fdd47569ae9dd0253f43a6151b4445926/docs/gui-automation-test-studio-design.md#52-输入和查询) | Runtime 立即关住后续变更，目标保持 `Pending` 或 Hold。不能凭重新握手或一个清理响应解除。恢复需确认真实退场、目标基线及引擎隔离范围，核对原票且不重放。 | V06 |
| A06 P1 | 普通部署混入组件、安装记录损坏或运行中切换。当前 `.ateext` 只识别算法 DLL 对，安装 ID 只覆盖应用和算法扩展。 [deploy.py](../tools/deploy.py) | 组件独立发布、由安装者选择并绑定完整安装集合。首次使用前验证信任记录、角色、字节与共享身份。同一 Studio 进程只加载一份 Runtime，损坏版本由可信普通包恢复。 | V07 |
| A07 P0 | 执行中断后用旧 RunArchive 复核 GUI，可能把缺少脚本身份当成普通结果，或把原票与另一批的附件、诊断或报告拼接。 [RunnerEvidence](../src/Ate.Runner.Core/RunnerEvidence.cs) · [RunArchive](../src/Ate.Engine/RunArchive.cs) | 启用 GUI 专用核验，按原票复核冻结计划、批准实现、设备无关的 GUI 会话、调用实例与附件。把已明确记录的不完整结果、账本核验失败和目标退场不明分开处理。 | V08 |
| A08 P1 | 仅安装 Headless Runtime 的控制机器崩溃后没有 Studio 可用。现有旧管理入口只管理普通 Runner 会话。 [RunnerCommand](../src/Ate.Runner.Core/RunnerCommand.cs) | 提供组件专用本机恢复入口，按原目标锁和存储复核，保护授权和证据边界。桌面与 CLI 共用恢复服务。 | V06、V09 |

## 首稿实施验收条件

| 编号 | 场景及预期结果 |
| --- | --- |
| V01 | 在普通 Studio、Runner 和 Headless 识别有效 GUI 格式、重名扩展、重复 `Format`、截断和超限输入。有效格式给出缺组件提示，其余按格式错误处理，CLI 返回 2。检查零连接、零 worker、零普通批次接纳。Visual/Script 正常打开、发布、执行及恢复，既有大体积 Visual 包能读入。 |
| V02 | GUI 包进入旧 `--run`、`--session`、远程下载/上传/激活/调试、旧恢复入口时均显式拒绝。批准包在读取后替换原文件，实际运行仍使用已冻结的原字节；修改批准记录绑定的计划、目标策略或实现摘要，准入失败且不创建运行。 |
| V03 | 用受控替身阻塞票号登记，并在首个 Before 断点、登记回调抛错及取消早于附加三个场景推进。关联前零可见暂停、零控制、零连接。已接纳取消只产生一张未附加的票。票号落盘失败仍可观察引擎取消和退场，重启后保持 Hold。额外覆盖连接先获准再取消，确认等待其退场。 |
| V04 | Studio 预览、桌面 Runner、Headless 通过不同账户或别名竞争同一目标。只有已取得锁的一方能连接，未授权直连和别名并行入口被拒绝。测试预览转运行、预览进程被终止、存储被移动或替换，以及普通工作区与 GUI 同时使用。 |
| V05 | 故障注入覆盖快照落盘后、`Pending` 落盘前后、引擎提交后、票号关联后、收据提交前后和 `Clean` 提交期间。检查日志尾部半写、引用对象丢失及写入结果不明。允许在明确从未接纳时维持原状态，已接纳的中断保留原票或 Hold。Windows、Linux 分别验证进程终止和文件系统断电恢复语义。 |
| V06 | 驱动目标在变更首字节后丢回包，或在服务端超时后迟到执行。验证后续变更和可继续暂停均被阻断。关闭进程、换宿主版本和重开同一目标仍保持 Hold。分别验证确认无残留、经授权的受控重启、引擎未知范围和证据不足的恢复结果。恢复前后检查原动作未重放。 |
| V07 | 三个无组件宿主还原、构建、发布和启动，核对实际依赖、ZIP、已加载程序集、菜单与后台活动。分别安装 Studio 编辑器和 Runner/Headless Runtime，验证仅首次使用加载且共享身份一致。覆盖损坏、缺件、错版、回滚、卸载和有无算法扩展的组合；已登记的历史与隔离在切换后仍可核对。 |
| V08 | ZoomButton 正例返回 0，完整的断言失败返回 1，未登记的目标在接纳前返回 2。找不到点击控件且引擎返回 Error、提前停止缺必需步骤、报告交付失败均返回 3，保留引擎原始状态。已接纳记录身份失配、已声称提交的附件丢失、快照或票据串换返回 2 并隔离。只重做报告时无目标连接。Studio、桌面 Runner 和 Headless 对同一已发布包的路径、证据与身份一致。 |
| V09 | 仅装 Runtime 的 Headless 主机上重启恢复。未授权账户和无证据确认不能清除 Hold，授权操作者能查看脱敏摘要并在核验后解除目标隔离。旧批次结果和中断原因原样保留。验证旧宿主识别不了新版状态时无法误接纳。 |

V01、V02 的入口测试、V03 的替身测试和 V07 的普通宿主基线可从宿主接缝开始。其余端到端条件在相应 Runtime 或编辑器完成后，与[上游 G01～G20](https://github.com/micro123/SimpleSharp/blob/ec99d44fdd47569ae9dd0253f43a6151b4445926/docs/gui-automation-test-studio-design.md#8-验收规格)一并执行。首稿核对时仅审阅当时的源码、既有用例和两份设计文档，未构建、安装或运行拟议组件。

## 首轮实施复核

首轮已完成宿主接缝、GUI 格式分流、独立 Protocol/Client、TestEngine GUI 步骤库、目标台账和 Headless 入口。`--run-gui`、`--gui-initialize` 和 `--gui-recover` 只在已加载 Runtime 后可用。组件清单校验与 `deploy.py stage-gui` 已加入，普通安装不携带 GUI 实现。

已执行的验证包括 `--gui-host` 的缺组件、损坏记录、票据登记失败、取消先于首步和目标台账尾部损坏，`--runner-core` 的既有 Runner 回归，以及 SimpleSharp Automation 的托管 Client、SessionInfo、PNG 分块、输入退场和定向文本场景。构建覆盖两个解决方案和 GUI Runtime，均无编译错误。

## Windows Headless 最小用例

`--gui-pack <plan> <project-id> <target-id> <output.atepkg>` 使用已加载的 Runtime 和当前目标策略编译 `TestPlanJson`，输出冻结运行包。标准输出为审批草稿 JSON，包含 `PackageId`、计划标识和实际组件摘要。发布方核对草稿后，以 `<PackageId>.json` 写入受保护的 `approvals/`。打包本身不创建可信审批记录。目标仍由部署方维护，`--gui-initialize` 为尚未绑定存储的目标创建台账并登记存储标识。

在 SimpleSharp 仓库构建 `dotnet build samples/ZoomButton/ZoomButton.csproj`。在 ate.net 仓库运行以下命令，将 `<zoom-bin>` 替换为 ZoomButton 的已有托管构建输出目录。

```text
dotnet run --project tests/Ate.Checks/Ate.Checks.csproj -- --gui-zoom <zoom-bin>/ZoomButton.dll
```

验收程序在临时配置和目标目录中调用 Headless 共用的 Runtime，单独启动离屏 ZoomButton 进程并使用自动分配的 TCP 回环端口。无审批时拒绝运行。审批后覆盖点击、状态断言、定向文本、截图、清理和原票回读。完整 Pass 返回 0，完整 Fail 返回 1，缺失点击控件返回 3 并保留 `Error / Indeterminate`。故意配置错误的应用标识后，重建 Runtime 仍读到 Hold，恢复正确的配置也无法提交新批次。目标只收到预期的两次点击。

另用 `dotnet publish src/Ate.Runner.Headless/Ate.Runner.Headless.csproj -c Release -r win-x64 --self-contained false` 发布普通 Headless，在临时目录用 `deploy.py pack`、`stage-gui` 和 `install --gui-automation` 安装实编 Runtime。检查普通发布依赖和组件文件缺席，调用安装后的 CLI 验证按需加载，篡改 DLL 后 `locate` 和加载均拒绝，随后回滚到普通版。安装验证使用临时许可证夹具与未登记目标，ZoomButton 执行使用测试进程内的 Runtime 入口和独立目标进程。原始产物未随仓库保存。

独立 GUI 工程的通用编辑器、桌面 GUI 包操作台、正式授权恢复、跨平台传输矩阵及断电级文件系统验证仍待实施或验收。`--gui-recover` 当前输出脱敏台账摘要。后续的[直流监视器联合仿真](panel-simulation.md)已使用 `Ate.GuiAutomation.Studio` 为可视化设备工程提供拾取和候选，验证了 Windows 双向进程身份核验的专用管道。该功能仅支持配套测试应用。

### Windows 桌面拾取

按 [Studio 使用指南](studio-guide.md#拾取控件) 打开演示窗口，搜索框和放大镜分别回填 `music.search.query` 与 `music.search.submit`。控件树改选后可撤销。将拾取后的计划另存、关闭并重新打开，运行通过，核对了 4 首结果、截图和原始票据。示例通过 Ate.Checks 启动临时目标并调用 GUI Runtime 的共享拾取逻辑。

构建 ZoomButton 后运行 `dotnet run --project tests/Ate.Checks -- --gui-zoom-pick <zoom-bin>/ZoomButton.dll`，等待蓝框，点击「点我切换颜色」。同一拾取逻辑返回 `zoom.toggle`，目标未输出业务点击。该检查覆盖独立桌面目标，尚未覆盖在 Studio 创建 ZoomButton 工程。原始产物未随仓库保存。
