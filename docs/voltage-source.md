# 用脚本实现直流电压源

电源测试计划引用 `source` 角色。[Ate.Power](../src/Ate.Power/VoltageSource.cs) 定义项目内的直流电压源接口 `power.dc.voltage-source` v1。接口身份、驱动提供方版本和脚本包版本独立维护。选择另一台已实现接口的设备时，只需修改工位绑定。

| 方法 | 输入 | 返回 |
| --- | --- | --- |
| `setVoltage` | `{voltage: 5}`，单位 V | `{}` |
| `enableOutput` | `{}` | `{}` |
| `disableOutput` | `{}` | `{}` |
| `readback` | `{}` | `{reading: {voltage: 4.99, enabled: true}}` |

回读数据类型为 `power.dc.reading` v1。数值单位由契约指定。示例测试步骤 `power.source.check` 先登记清理，再设定电压、开启输出、回读和比较容差。清理调用关闭输出并再次回读，验证 enabled 为 false。该步骤用于软件仿真，未涵盖实机所需的限流、量程、保护、稳定等待和独立安全验证。

## 编写驱动

从[示例插件目录](../tests/Ate.Checks/Fixtures/Power/VoltageSource)开始。把 [device-interface.json](../tests/Ate.Checks/Fixtures/Power/VoltageSource/device-interface.json) 和 [source.js](../tests/Ate.Checks/Fixtures/Power/VoltageSource/source.js) 列入 plugin.json 的 Files。脚本用 CommonJS 导出上述四个同步函数以及生命周期函数 `verifySafeState()`。后者在连接和恢复核验时返回布尔值。每个已连接的模拟设备拥有独立脚本进程，模块变量在此连接内保留。

宿主显式选择已锁定且授予 driver 角色的插件。以下示例中的 plugins 是工程的 PluginLock，data 是引擎存储。

```csharp
var driver = new ScriptDeviceExtension(plugins, "demo-source", VoltageSource.Contract.Identity);
var registry = TestRegistry.Create(new PowerExtension(), driver);
await using var host = new TestEngineHost(registry, data);
host.Devices.Add(new("supply", driver.ProviderId, 1, new Dictionary<string, TestValue>()));
await host.Devices.ConnectAsync("supply");
host.ConfigureStation(new("A", [new("source", "supply")]));
```

[脚本适配器](../src/Ate.Engine/Scripts/ScriptDeviceExtension.cs) 仅接受仿真驱动和公开的结构化数据，拒绝敏感端口、附件及无结构约束的数组和记录。它复用现有脚本工作进程和插件依赖授权。插件声明在组合阶段校验，实际导出在连接时验证，数据在每次调用时验证。脚本无法通过返回值自行声明真实设备身份。宿主仍需选择可信插件。

## 复验

在仓库根目录运行 `dotnet run --project tests/Ate.Checks -- --power-source`。[验收程序](../tests/Ate.Checks/VoltageSourceChecks.cs) 打包并读取示例插件，以同一份计划分别驱动 C# 和 JavaScript 仿真电源。设定 5 V，回读 4.99 V，容差 0.02 V 时通过，收紧到 0.001 V 时判定失败。还检查授权、版本、单位、缺少方法、错误回读及无法关断时的隔离。Windows 本机已验证，原始产物未随仓库保存。

## 在 Studio 中调试

从「视图 → 设备与通信…」打开独立工作区，也可以在仓库根目录运行 `dotnet run --project src/Ate.Studio -- --device-bench`。

1. 选择工位 A 或 B。测试计划始终使用 `source` 角色，设备名和通信配置随工作区保存。
2. 选择 C# 内置驱动或 JavaScript。脚本编辑器使用[内置电源模板](../src/Ate.DeviceRuntime/Simulation/Drivers/source.js)，支持恢复模板与撤销恢复。
3. 选择 TCP 回环或虚拟 UART。端口 0 由系统分配。虚拟 UART 使用内存字节流，记录波特率，不模拟电气或物理时序。可选 LF 或 CRLF。
4. 「验证连接」打开新的模拟仪器，检查身份、驱动导出和初始输出状态，然后关闭连接。打开配置只读取文件。验证和运行会执行脚本，使用前请先检查来源。
5. 「运行测试」按当前编辑内容创建新会话，查看回读、误差、关断结果和通信记录。用「取消」请求停止并等待通信退场。出现隔离时，测量即使符合容差也不能放行。
6. 「打开报告」查看由同一次运行生成的离线 HTML。同目录提供 CSV 与 JSON。运行数据保存在 Studio 数据根下的 `DeviceBench`，通信记录附件按操作 ID 关联票据，包含调用顺序、方法和发送或应答状态。发送完成不证明设备已执行。
7. 「另存配置」以新文件名保存 `.atebench`，包含脚本源代码和参数。重新打开可继续编辑。配置不会自动安装为生产驱动，也不会加入 Runner 运行包。

## 脚本复用服务

[脚本适配器](../src/Ate.Engine/Scripts/ScriptDeviceExtension.cs) 对接 [Worker 通信接口](../src/Ate.Engine/Scripts/ScriptServices.cs)。普通 `driver` 权限只提供原有仿真模式。使用通信服务需在 `device-interface.json` 声明依赖，并由宿主授予匹配的 `ScriptServiceGrant`。以下声明对应本例。

```json
{
  "Interface": "power.dc.voltage-source",
  "Version": 1,
  "Methods": ["setVoltage", "enableOutput", "disableOutput", "readback"],
  "Requires": [
    { "Alias": "scpi", "Contract": { "Id": "communication.scpi", "Version": 1 } }
  ]
}
```

[示例宿主](../src/Ate.DeviceRuntime/Simulation/DeviceBench.cs) 通过 `TestRegistry.CompileServices` 编译显式绑定，授权覆盖入口 ID、完整 PluginLock、依赖版本、摘要、权限、服务计划和宿主策略。使用 `ScriptDeviceExtension.BindDevices` 可将同一插件绑定到多个具体设备。一个连接拥有一个 Worker 和一个私有服务作用域。脚本方法为同步函数，只有父进程持有连接。单次设备方法最多请求 32 次服务，参数和返回数据合计最多 128 KiB，设备 RPC 共用 8 秒上限，嵌套通信还受步骤和通道超时限制。

[电源策略](../src/Ate.Power/ScpiSource.cs) 只接受与当前方法及输入匹配的模拟指令。设定值必须与计划一致，回读按顺序查询电压和输出状态，宿主核对实际应答与脚本返回值。清理和初始状态核验直接使用宿主策略。Worker 故障时，健康通道仍可关断和核对。通信状态未知时退出旧会话，禁止重放，重新连接也须独立核验。这个策略仅为该模拟型号定义。接入新协议需要提供受信任的宿主适配策略。

[温度脚本](../src/Ate.DeviceRuntime/Simulation/Drivers/temperature.js) 通过 `transport.exchange` 使用定长二进制帧。该只读示例限制寄存器地址、帧长和请求次数，校验 CRC16 并解析有符号温度。[模拟传感器及策略](../src/Ate.DeviceRuntime/Simulation/TemperatureProbe.cs) 由专项测试调用。当前 Studio 配置窗口面向直流电压源。

## 通信验收

在仓库根目录运行以下命令。Windows 已通过回环 TCP、虚拟 UART、脚本授权、超时及迟到应答、断线、取消、脚本错误、伪造读数、错误写入、关断失败、三工位互斥与并行、报告校验和二进制帧检查。工作区测试覆盖保存重开、连接、切换驱动、编辑器模板、运行和报告。Win32 测试会短暂显示窗口，测试使用注入的文件路径。原始验收产物未随仓库保存。

```powershell
dotnet run --project tests/Ate.Checks -- --communication
dotnet run --project tests/Ate.Checks -- --device-bench --compact
dotnet run --project tests/Ate.Checks -- --device-bench --win32
```

本轮使用可信插件和独立进程进行软件仿真。没有验收实际仪器、物理 UART、真实保护与独立关断、第三方插件沙箱或跨平台部署。
