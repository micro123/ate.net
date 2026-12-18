# Studio 与 Runner 实施和验收

按[已复审方案](studio-runner-remote-design.md)和[验收矩阵](studio-runner-remote-review.md)推进。设计通过与产品验收分别记录。

## 入口和目录

桌面版继续用 `Ate.Runner [--stations <台架>] [--data-root <数据目录>] [运行包]`。无界面版单独生成 `Ate.Runner.Headless`，只依赖共享核心和引擎。两者均支持以下本机命令，示例将 `<runner>` 替换为对应的可执行程序。服务启动后默认不对网络监听。

```text
<runner> [--stations <台架>] --service <数据目录>
<runner> [--stations <台架>] --session <数据目录>
<runner> [--stations <台架>] --run <运行包> <数据目录> <编号...>
<runner> --stations <独立台架> --run <运行包> <数据目录> --station <工位> <编号>
<runner> --manage <数据目录> status
<runner> --manage <数据目录> exit
```

同一数据目录的几个入口互斥。与数据目录相邻的同名 `.runner` 目录保存该实例的状态，须一同保留。本机管理客户端仅联系已有的前台会话或服务。命名管道限定同账号，Linux 使用 Unix 域套接字。管理和执行不依赖标准输入继续读写。`--session` 延续一行一条 JSON 的协议，新增 `{"Action":"discard","Station":"S01"}` 放弃该站准备。整批模式省略 `Station`。已启动的任务先取消，已完成的任务按原流程复核与换件。

## 本机开启与局域网连接

以下命令在 Runner 本机运行。示例限本机回环验证。两机直连时改为 Runner 指定网卡的单播地址。开启前确认处于受控测试网络。当前明文协议无身份认证，任何可达客户端都可尝试使用已开放的能力。

```text
<runner> [--stations <台架>] --remote-debug 127.0.0.1 48020 --service <数据目录>
<runner> --manage <数据目录> enable 127.0.0.1 48020
<runner> --manage <数据目录> permissions true false
<runner> --manage <数据目录> disable
```

- 第一行显式启动时开启，也适用于 `--session`。第二行用于已经启动且尚未开启的实例。监听失败保持关闭。关闭远程仅撤销接入，不退出或打断本机常规任务。每次开启分配新的监听标识。
- `permissions` 两个开关依次允许远程切换常规版本和调阅其他批次。默认均关闭，重启不保留。远程操作没有本机管理接口，无法更换接线或代办扫码、签收。
- 发现使用选定网卡的 mDNS 服务 `_ate-runner._tcp.local.`，同一端口承载 TCP 控制与单次文件传输。只有成功绑定且网卡支持组播才公告。回环地址、发现不可用或组播受限时手动输入地址及端口。
- 每个完整运行包最多 65,000,000 字节，脚本包最多 5,000,000 字节。按完整包 SHA-256 去重，最多 128 个候选、合计 512,000,000 字节，另预留 128,000,000 字节。满额时拒绝新包。接收只暂存，不开测或改变常规包。
- 本机 `load` 只对本次会话生效。`{"Action":"promote"}` 将空闲时已打开的包设为当前。`{"Action":"restore"}` 用当前台架重新核对持久版本，未设置版本时清除本次装载。重启接线与持久版本不一致时，先核对现场，再明确恢复。

## 批次与中断

- 扫码准备、排队、等待仪器、收尾、待签收和待换件均占用台架。独立任务逐件管理，整批统一办理。准入前取消排队不占号。通过准入后先完成清理、核对归档与必需报告，再交还执行名额。
- 重启会核对全部未交接记录。临时运行包和原配置的副本只用于处理原批次。签收后还要换件。纯服务列出未决状态，可先退出，改用相同数据目录启动桌面或本机会话。正常取消的部分结果可以复核签收，依赖完整证据的回放仍不可用。
- 本机用 `--manage <数据目录> status` 检查 `Holds`。优先找回原始证据，重启重新核对。只有在原记录已保留、执行确实停止且资源已释放后，管理员才能用 `--manage <数据目录> interrupt <批次号> "<处理理由>"` 登记无法恢复的中断。处理后重启，原占号与中断记录保留。此操作不会签收或生成成功结果。
- 本机历史查询按批次协调。写入和核验中的批次显示处理中，其他已完成批次可照常读取。

## 独立发布

发布方式为框架依赖，目标机安装对应架构的 .NET 10 运行时。以无界面版为例，以下命令在仓库根执行。

```sh
dotnet publish src/Ate.Runner.Headless -c Release -r linux-x64 --self-contained false
python3 tools/deploy.py pack --app Ate.Runner.Headless --rid linux-x64 --version local-check
python3 tools/validation/check-hosts.py build/managed/publish/Ate.Runner.Headless-linux-x64.zip
```

- `Ate.Runner.Headless` 允许 `linux-x64`、`linux-arm64`、`win-x64`。`Ate.Studio` 和 `Ate.Runner` 允许 `linux-x64`、`win-x64`。替换上述工程名、应用名和平台标识。桌面应用另传 `-p:SimpleSharpNativeDir=<原生构建目录>`，使用目标平台原生文件。
- 新清单校验入口、架构、依赖图、原生文件、执行权限和文件摘要。每个应用和平台采用独立安装目录。`--version local-check` 仅用于本机验证。用 Git 版本标记发行包时需另加 `--check-revision`。旧 Windows 包继续按原两种清单验证。
- 在本机检查了 Linux x64 三个发布目录的打包、安装及回读。无界面服务从独立安装目录启动，去掉显示会话与原生库目录后仍可查询和退出。Linux ARM64、Windows x64 无界面包只验证交叉发布文件和清单。Linux 桌面检查使用现有 Debug 原生库。Windows 桌面原生发布与跨机运行待验。

## 复验

在仓库根目录构建 `dotnet build Ate.slnx`，设置 GUI 所需的原生库路径后运行 `dotnet build/managed/bin/Ate.Checks/debug/Ate.Checks.dll <选项>`。下表只记录实际覆盖的环境。原始轨迹和临时数据不随仓库保存。

|选项|场景与边界|
|---|---|
|`--remote`|Linux x64 真实 TCP 连接。上传、重传、空表、扫码顺序、切换台架、版本回退、待换件互斥、中途接入与重启。额外设置 `ATE_MDNS_ADDRESS=<本机测试网卡地址>` 可实测同机组播公告、二次解析、握手与撤销。IPv6 作用域和缺失事件通过消息级验证。|
|`--runner-core`|Linux x64 的独立进程。前台等待输入时查询和退出、目录别名互斥、重启身份、无效扫码与放弃准备、无界面整批仿真。|
|`--runner-core` 恢复用例|移走临时包和接线文件后从另一种宿主恢复两个工位，错批回执阻止启动。正在核验时移走接线快照，下一工位没有占号。强制中止进程后复核中断，未产生回执。|
|`--operator --published`|设置 `ATE_RUNNER_EXE` 指向对应发布入口。Linux x64 桌面 Runner 命令模式和独立无界面包分别验证脚本进程、取消、错误、签收、重启与占号。|
|`--stations`、`--operator`、`--monitor`|现有动态工位、操作台及监视回归。GUI 采用离屏后端。|

尚未将跨平台互通、实际仪器运行或长期运行列为通过。
