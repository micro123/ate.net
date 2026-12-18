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

目前入口为宿主 API 和验收程序。Studio 图形化接口选择、随运行包交付驱动和实机接入仍待实现。

## 后续设计：脚本复用通信扩展

以下接口仍处于设计阶段。工位负责把 source 绑定到设备、驱动及通信配置。TCP 客户端与串口适配器提供字节流，SCPI 文本协议可叠加在任一字节流上。终止符、串口参数、端点和超时由配置决定。驱动只声明所需的通信接口、版本和逻辑别名。普通 driver 授权继续只允许仿真，实际通信需由宿主单独批准。

以直流电压源为例，测试步骤调用 setVoltage，设备脚本将参数转换为该型号的指令。脚本只能调用注入的 scpi.command 或 scpi.query。对使用私有帧的仪器可单独授予有界的字节交换接口。仅授予 SCPI 的设备不同时暴露底层字节流。脚本不能自行选择端点、创建连接、索取凭据或释放宿主持有的租约。

宿主持有 SimpleSharp.Communication 会话。在一次设备调用中，脚本工作进程可发送多个通信请求，父进程校验当前工位、设备代次、租约、调用 ID、请求序号、剩余期限和数据预算，再转交已绑定的协议。查询的写入和响应读取应作为一次事务。登记通信证据时关联原操作票据，区分未发送、已发送且确认和状态未知。取消后等待底层操作退场，未知结果禁止直接重发，残留响应不能交给下一次查询。清理和独立状态核验不依赖失效的脚本进程。

先以回环 TCP 仪器和模拟串口验证同一份 SCPI 脚本，覆盖分段响应、超时、断线、脚本退出、迟到回复、越权及两个工位竞争同一通道。实机串口、仪器保护和安全关断单独验收。
