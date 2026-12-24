# 标准仪器与帧协议仿真

要读取台架上的示波器，请参阅 [ZUS 示波器采集与回放](zus-scope.md)。组合「设置双路输出」和「读取电压波形」两个通用步骤的工程见[双路信号直连](fy3900-direct.md)。可用模拟设备练习，再在 Studio 或桌面 Runner 配置本机适配。下文演示工程仍使用仿真。

Visual/9 新增标准交流电压源 `power.ac.voltage-source`。可设定有效值和频率，开启、回读及关闭输出。回读包含电压、频率和开关状态。要在一台模拟仪器上提供交直流输出及电子负载，见[组合设备实操](composite-devices.md)。

在 Studio 的「产品模板」中可直接打开下面两个工程。它们使用内置 JavaScript 驱动。单独调试某个方法时，在「视图 → 驱动开发」选择接口和方法，检查脚本后点「执行方法」。每次方法调试从新会话开始。验证多个方法的状态变化时，请运行完整序列。

## 10 Ω 电阻与纹波

1. 选择「标准仪器 · 10 Ω 电阻与纹波」。在「设备角色」检查八个角色和各自的模拟连接。
2. 在「测试序列」展开「温控与布线」。温控目标为 35 °C，继电器闭合，矩阵接通第 1 行第 1 列，直流电流源设置为 0.5 A。单步查看设定和回读。
3. 选择「采集电压波形」，确认 CH1、DC、200 点、250 µs。运行后查看原始输出和运行历史。检查电流、电压、功率、纹波峰峰值和关断记录。
4. 将矩阵改为第 1 行第 2 列，或把触点闭合设为「否」。再次运行应超限，电压和电流均为 0。撤销后改用 CH2、AC，检查 20 mV 峰峰值。示例限值针对 CH1 直流采样，此时不合格符合预期。
5. 选择矩阵、温控器、继电器或电流源的「拒绝关闭」故障，检查错误及清理记录。示例在正常流程末尾显式关断。无论是否走到收尾，在首次设定或使能前还会登记独立的宿主关断及回读。

| 接口 | 可调参数或方法 | 返回与仿真约定 |
| --- | --- | --- |
| 直流电流源 | 0–2 A，开启、关闭、回读 | 启用后驱动固定 10 Ω 电阻，0.5 A 对应 5 V |
| 继电器 | 布尔值控制闭合，独立断开 | 回读布尔状态，标量 1 为闭合，0 为断开 |
| 4 × 8 开关矩阵 | 行 1–4，列 1–8，单选或全断开 | 地址为行号 × 100 加列号，0 表示全断开。示例只将 101 接至负载 |
| 直流电压表、电流表 | 测量 | 读取本站电路的 V 和 A |
| 直流功率分析仪 | 同一次查询返回电压、电流、功率 | 以 W 作为主读数，默认 2.5 W。完整记录保留三项 |
| 数字示波器 | CH1 或 CH2，DC 或 AC，8–256 点，10–1000 µs 整数 | CH1 观察端电压和 100 Hz、峰值 20 mV 的正弦纹波。CH2 为二分压。AC 仅保留纹波 |
| 温度控制器 | 0–80 °C，启动、停止、回读 | 停控时为 23.5 °C，启用后立即达到目标。未模拟热惯性 |

原有[直流模块](device-projects.md)继续使用电压源、电子负载、万用表和温度采集。操作多个独立电源时可以分别设定与回读。启用测量本站电路的外部表、分析仪或示波器时，只能有一个明确的激励源，每种负载或开关至多一个。电流源使用固定电阻，不能再接电子负载或电压源。已声明的激励、负载和开关必须有启用的操作，防止因禁用整组步骤而意外改用参考值。未声明电源时，独立测量接 4.99 V 参考源，默认 0.5 A，串联电阻 0.03 Ω。已声明且关闭的激励源输出为零。共享测量设备在前一工位退出后按下一工位重新选取电路。

## Modbus、CAN 与串行帧

在「模拟协议 · Modbus、CAN 与串行帧」运行默认序列。「驱动开发」可选择「十六进制」查看下一次模拟交换。默认只显示字节数和耗时。脚本每次只能请求一次与本次方法参数相符的帧，宿主独立核对整帧和全部返回值。

| 接口 | 传输与参数 | 默认结果 |
| --- | --- | --- |
| Modbus RTU | 虚拟 UART，功能码 03，CRC16 | 从站 1，起始地址 0，读取两项 1000、1001 |
| Modbus TCP | 回环 TCP，功能码 03，按会话递增事务号并校验 MBAP | 同一地址空间，与 RTU 首值之差为 0 |
| CAN 数据帧 | 内存接收帧，标识 384–399（0x180–0x18F），数据偏移 0–7 | 数据为标识低字节加偏移量，首字节为 128 |
| 自定义串行采集 | 虚拟 UART，通道 1–4，4 字节请求、6 字节应答，异或校验 | 以大端毫伏返回，通道 1 为 2.6 V |

Modbus 从站号 1–4，寄存器地址 0–15，一次读取 1–8 项，不得越过末端。模拟寄存器值为从站号 × 1000 加地址。可在「设备角色」或单个工位切换错地址、错长度、截断、事务号或校验错误等适用故障。协议只读，CAN 使用内存封装，未仿真物理总线、仲裁、错帧重发或厂商接口。回环和虚拟串口不开放用户指定端点。

## 保存、发布与复现

新接口使用第 3 版驱动草稿和第 4 版可视化工程、运行包。原四种仪器仍使用第 2 版驱动草稿及第 3 版设备工程。打开工程、发布或回看历史均不调用驱动。第 4 版部署需要带 `Ate.Instruments` 的 Studio 和 Runner。仪器扩展可以在本机管理页停用，自定义驱动仍按[独立授权流程](device-projects.md)交付。

在 Windows PowerShell 中把尖括号替换为本机目录，使用未占用的文件名和空包目录。默认四工位，八设备模板同时使用 32 个设备 Worker，达到单宿主进程上限。需要更少工位时导出工位配置，在 Runner 使用 `--stations <profile>.atestations` 并传入匹配的序列号。

```powershell
& '<studio>/Ate.Studio.exe' --create-instrument-example '<projects>/InstrumentCircuit.atevis'
& '<studio>/Ate.Studio.exe' --publish-visual '<projects>/InstrumentCircuit.atevis' '<packages>'
& '<headless>/Ate.Runner.Headless.exe' --run '<packages>/InstrumentCircuit-v1.atepkg' '<runs>/circuit' SIM-A SIM-B SIM-C SIM-D
& '<studio>/Ate.Studio.exe' --create-protocol-example '<projects>/ProtocolCheck.atevis'
& '<studio>/Ate.Studio.exe' --publish-visual '<projects>/ProtocolCheck.atevis' '<packages>'
& '<runner>/Ate.Runner.exe' --run '<packages>/ProtocolCheck-v1.atepkg' '<runs>/frames' SIM-A SIM-B SIM-C SIM-D
```

记录保留设备角色、通信类型、脚本摘要、结构化参数和回读。示波器使用必需的 `InstrumentFloat64LE/v1` 附件。原始波形、有效值、均值、峰峰值和频谱使用同一批采样。历史按运行号、步骤调用、角色、设备代次、物理身份、通道、采样设置及内容摘要验证。200 点、250 µs 的默认设置覆盖五个周期。频谱使用不超过记录长度的最大 2 的整数次幂点数，256 点时分辨率为 15.625 Hz，100 Hz 信号的峰值频点为 93.75 Hz。

## 软件验收

从仓库根目录逐条运行。窗口测试默认离屏，在 Windows 可附加 `--win32`。

```powershell
dotnet run --project tests/Ate.Checks -- --standard-instruments
dotnet run --project tests/Ate.Checks -- --frame-protocols
dotnet run --project tests/Ate.Checks -- --instrument-desktop --win32
dotnet run --project tests/Ate.Checks -- --driver-probe
dotnet run --project tests/Ate.Checks -- --driver-desktop
python3 tools/validation/check-hosts.py --device-system <studio-zip> <runner-zip> <headless-zip>
```

Windows x64 软件验证通过。覆盖 16 个模板、33 个方法，结构化草稿、参数校验、双工位共享示波器、回放与证据损坏、伪造脚本结果、取消及关断失败，另在三个独立安装目录验证从 Studio 创建和发布到两种 Runner 出报告。原始日志、截图和临时包未随仓库保存。未在真实设备、物理总线或其他平台上验收。
