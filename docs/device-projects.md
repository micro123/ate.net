# 在 Studio 和 Runner 中使用模拟仪器

设备工程目前只接入程序自建的回环 TCP、虚拟 UART 和内存模拟设备。回环服务由本次运行创建和释放，配置中不接受目标地址或系统串口。模拟身份、读数和关断结果只能说明软件行为。实际仪器、物理时序、保护、校准及真实台架吞吐均未验收。

## 发布一次，切换台架

1. 打开 Studio 的「视图 → 设备与通信」，使用内置电压源模板。在独立工作区验证连接并运行精度测试。使用「另存配置」保存 `.atebench`。也可从「产品模板」直接选择直流电压源。
2. 在 Studio 主窗口选择「文件 → 从设备配置新建工程」。工程复制角色、脚本、传输、波特率、结束符、时限、设定值与容差。连接端口在每次正式运行时自动分配。调试时的 A/B 选择不会限制正式台架。
3. 选择「设置电压」，在属性中修改固定值或绑定同单位的上游数值。在「规格库」修改电压范围。设置 5 V 时，模拟源回读 4.99 V，容差 0.02 V 时合格，0.001 V 时超限。编辑后保存 `.atevis`。重新打开工程不需要原调试配置。
4. 在「工位与仪器」中生成工位。选择角色，按行分配模拟资源、传输、超时和故障。整机共用时各站使用同一资源名和相同的通信配置。每站独立时资源名不同。选择「导出配置」保存 `.atestations`。使用单步检查设压、开启、回读和判定，选择「继续」或「停止」。
5. 发布 `.atepkg`。Runner 打开运行包和工位文件，按配置扫描序列号。切换台架时保留运行包，重新载入工位配置。可在报告、Studio 运行历史和过程记录中核对工程、运行包、工位配置、驱动摘要、设备身份、操作和清理记录。

下列命令使用 PowerShell。将尖括号占位符替换成本机位置，工位数量和编号须与配置匹配。脚本和文件路径均为调用者已有的输入。

```powershell
& '<studio>/Ate.Studio.exe' --publish-visual '<project>/SourceCheck.atevis' '<packages>'
& '<runner>/Ate.Runner.exe' --stations '<project>/one.atestations' --run '<packages>/SourceCheck-v1.atepkg' '<runs>/one' SIM-01
& '<headless>/Ate.Runner.Headless.exe' --stations '<project>/two.atestations' --run '<packages>/SourceCheck-v1.atepkg' '<runs>/two' SIM-02 SIM-03
```

## 安装与核准驱动扩展

Studio 的「视图 → 设备扩展管理」和「设备扩展」页显示宿主提供的能力、已安装脚本、精确依赖、脚本源码以及当前版本和权限。这里的 `.ateext` 是 `ATE.NET/DeviceExtension/1` 格式的单文件 JavaScript 设备包。已有算法扩展的登记清单、DLL 和 GUI 自动化组件仍沿用各自的部署流程。

1. 选择「安装驱动包」，查看完整内容摘要、依赖、接口、源码。首次安装不授权。用可信来源提供的摘要核对内容。摘要只能检查内容一致性，不能证明作者身份。
2. 选择「仅 Studio」「仅 Runner」或「Studio 和 Runner」，确认「授权并启用此版本」。同一标识同时只有一个当前版本。点击「检查当前工程」可以看到本机两个角色分别缺少的权限。
3. 更新时先增加版本号再打包。同一标识和版本的不同内容会被拒绝。启用新版本只影响之后的任务。运行中的任务已冻结原选择。引用旧版的包需要回滚到该版本，或更新工程并重新发布。
4. 撤销授权立即阻止后续使用该摘要的任务。回滚不会恢复已撤销的授权。卸载前先撤销该版本授权。停用模拟通信会同时影响依赖它的 SCPI 驱动。

三种宿主共用相同的本机管理命令。下例将 `<headless>` 和 `<drivers>` 替换为本机目录。执行授权前另行核对 `inspect` 返回的 `Digest`，用该完整值替换 `<digest>`。

```powershell
$hostExe = '<headless>/Ate.Runner.Headless.exe'
& $hostExe --device-extensions inspect '<drivers>/source.ateext'
& $hostExe --device-extensions install '<drivers>/source.ateext'
& $hostExe --device-extensions list
& $hostExe --device-extensions enable '<digest>' runner
```

可用 `disable <digest>`、`remove <digest>`、`rollback <current-digest>` 和 `module <module-id> on|off` 管理本机状态。管理命令只从本机进程入口调用。目录默认为当前用户本地应用数据下的 `Ate.Net/DeviceExtensions`。部署时可由宿主环境变量 `ATE_DEVICE_EXTENSION_ROOT` 指定受信任的独立绝对目录，按本机用户权限保护该目录。用户或服务账号不同的机器应分别核准。请勿使用测试工程目录或运行包的解压目录作为授权目录。运行包和工位文件不会写入该目录。

## 版本、授权和恢复

- 设备工程使用 `Schema = 3` 和 `ATE.NET/Visual/3`。含连接覆盖的工位文件使用 `Schema = 2`。原 Visual 1、Visual 2 与无覆盖的工位文件沿用原格式和最低读取版本。设备包只走本地运行路径，远程调试和传输没有新增格式权限。
- 打开、检查、发布均不执行设备脚本。模拟驱动使用精确版本和内容摘要，本地执行授权单独检查。后台服务与 Studio 须各自满足本机授权要求。
- 同进程跨批次按资源名忽略大小写预约。单次运行从第一步到核验关断全程保留设备租约。批内共用同一设备会话，独立批次等待前一批次的全部会话退出。包含旧式逐步租约的工程不能和另一个整次持有同名资源的工程交叉占用。
- 每个设备工程最多声明 32 个角色。每个宿主进程最多同时预约 256 个不同的模拟资源，其中最多 32 个设备脚本进程。整批模式按实际需要连接的资源总数计，独立启动按已进入的任务计。超限时新设备包在占号前拒绝。
- Runner 接纳后若身份验证、连接或存储发生故障，未获得运行号的工位会保持待复核，重启不会重跑。核对现场状态和记录后，通过原有本机中断处置流程登记原因。已有序列号预约仍有效。不能把某一步合格等同于整次运行成功。

## 本地验证

从仓库根目录执行下列命令。Windows 可给窗口检查附加 `--win32`。默认使用离屏后端。

```powershell
dotnet build tests/Ate.Checks
dotnet run --no-build --project tests/Ate.Checks -- --device-project
dotnet run --no-build --project tests/Ate.Checks -- --device-desktop
dotnet run --no-build --project tests/Ate.Checks -- --device-extensions
dotnet run --no-build --project tests/Ate.Checks -- --extension-desktop
```

本机扩展检查使用独立临时目录，验证了 Studio 和 Headless 跨进程授权隔离、依赖缺失、目录与包篡改、版本切换、回滚、撤销和卸载。

在 Windows x64 验证了同一包在桌面单工位 TCP 与 Headless 双工位共享 UART 执行，另用 Studio 与桌面 Runner 窗口完成导入、保存重开、单步、发布、混合传输双工位执行及归档检查。覆盖非法版本、修改包、缺少授权、批次容量、资源冲突、取消、关断未确认、连接异常及重启复核。旧工位、Visual 和页面回归使用 `--stations`、`--visual`、`--pages`、`--runner-core`。验证产物不随仓库保存。

设计边界见[设备工程设计](device-project-design.md)，模拟协议与 Worker 机制见[电压源驱动](voltage-source.md)。
