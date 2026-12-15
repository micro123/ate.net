# JavaScript 脚本工程

目标是在 ATE.NET 内编辑、运行和发布模拟设备驱动、测试项及流程。桌面宿主首次构建时还原 Jint 4.10.1。交付后的脚本是普通 UTF-8 文本，使用者无需 .NET SDK、Node.js 或单独构建脚本。宿主仍需对应的 .NET 运行时和 SimpleSharp 原生库。

## 第一个工程

1. 启动 `Ate.Studio.exe`。首次打开会在仿真根的 `projects/LoadSweep/` 生成可编辑示例。输入另一个工程名并点“文件 → 新建三文件示例”会从内置示例生成副本。点“打开工程目录”在文件管理器中定位。
2. 点“驱动”“测试项”“流程”切换文件。编辑留在内存中，点“保存全部”写入磁盘。退出应用前请保存。“还原”同时恢复全部文件到上次保存或载入的状态。外部编辑器改动后点“打开”重载。遇到磁盘冲突时，先另行复制想保留的更改，再撤销并重载。
3. 选 A 站，点“检查”和“运行仿真”。检查会执行模块顶层及流程到第一次 yield，验证入口、首个请求和宿主计划。实际测量和后续分支需要试跑。正常示例有 6 步，1 A 时输出 4.98 V。切到 D 站，0.5 A 时输出 4.92 V，偏差复核为 −1.6%，共 5 步。
4. 试着把驱动中 D 站的 0.18 改成 0.03，直接点“运行仿真”。本次运行按编辑器中的快照执行，预期 D 站改为 6 步合格。无需退出程序。点击“还原”可恢复已加载内容。
5. 点“保存 → 发布 → 导出运行包”，选择新的 .atepkg 路径。发布只检查 A 至 D 四站入口和首项，应在交付前试跑完整流程。Runner 可独立打开这个文件，录入四个序列号后启动。默认 A、B、C 合格，D 超限。
6. 工作台可拖动左右和底部分隔条，“视图 → 重置窗口布局”恢复默认比例。“接线”打开设备属性面板，点击顶部角色轮换设备，应用才会修改草稿。检查驱动函数引用后再发布。原操作台及其连续工位、历史入口见 [兼容操作台](../README.md#兼容操作台)。

## 三文件工程契约

| 文件 | 入口 | 职责 |
| --- | --- | --- |
| [driver.js](../src/Ate.Studio/Scripts/Example/driver.js) | `exchange(command, argument, station)` | 根据指令和数字参数操作虚拟台架，返回有限数字。可用模块变量保持本次运行的设备状态 |
| [items.js](../src/Ate.Studio/Scripts/Example/items.js) | `evaluate(item, raw, argument)` | 按项目名对原始读数求值，返回有限数字。可以实现换算、偏差和按次累计等逻辑 |
| [flow.js](../src/Ate.Studio/Scripts/Example/flow.js) | `function* flow(station, serial)` | 同步生成器，可使用函数、局部变量、循环、条件和 yield* 子流程。每次 yield 提交一项，收到结果后继续 |

下面的流程可直接替换示例 flow.js，沿用同一驱动和测试项。

```javascript
function* flow(station, serial) {
    for (const amps of [0.2, 0.4, 0.8]) {
        yield test("加载", "load", amps, "identity", "A", amps, amps);
        const v = yield test("稳态电压", "voltage", 0, "identity", "V", 4.95, 5.05);
        if (!v.pass) break;
    }
}
```

`test(label, command, argument, item, unit, low, high)` 为宿主提供的请求构造函数。流程文件中保留 test、sequence、begin、advance 四个名称。四个文本字段不可为空或含控制字符，最长 64 个字符。argument、low、high 为有限数字。单位是结果标签，无单位换算。驱动和测试项收到相同的 argument。每个请求固定调用一次驱动和一次测试项，宿主用包含上下界的区间比较，向流程返回 `{ raw, value, pass }`。任一超限会保留最终失败，即使后续复测通过。异常、超限和取消分别记录。

## 从空白工程搭建两种产品

1. 在脚本工程输入新名称，点“新建空白”，再点“序列 → 安装示例库”。此操作仅适用于未写入内容的空白工程。它填入四种模拟驱动、测试项、默认流程与规格预设，序列仍为空。想直接体验完整例程，可用另一个新名称点“新建多仪器工程”，或从命令行启动 `Ate.Studio.exe --lab`。
2. 点右侧项目名轮换测试项，输入分组、参数、下限和上限，按下表顺序逐行点“追加步骤”。默认流程按列表顺序运行全部启用项。点“下一步骤”循环选中，修改后点“更新步骤”。“上移”“启用 / 禁用”和“删除”立即改动草稿。切换步骤或返回会放弃尚未应用的输入。
3. 返回编辑器，查看“台架”中的 `lab.json` 和“流程”中的 `yield* recipe()`。点“保存全部”。脚本和台架可用“差异”按行对照上次保存的内容，“撤销”逐步还原最近 64 次编辑。“还原”恢复全部文件。重新打开工作台会恢复上次工程、文档和记住的断点行，未保存文本不会跨进程保留。
4. 点“驱动”，右侧输入行号 5，选择 A 站，点“调试”。在设置电流前可见 `amps = 1` 和调用栈。点“单步”进入下一条可执行源码，再点“继续”。卸载时同一断点还会停一次。可点“取消”结束调试。切到 D 站试跑，应看到电压和纹波两项超限。
5. 点“发布 → 导出运行包”，在 Runner 中装载该版本并启动一批仿真。结果面板保留序列号和各站判定，可打开当批报告。Runner 的记录与 Studio 兼容操作台的历史目录分开。
6. 回到工程，点“序列 → 套用 DC12”。这会更新产品、电压、内阻和所有已匹配项目的上下限。核对后返回并保存、发布，得到第二版。也可以另建一个多仪器工程，再套用 DC12，分别保留两套工程。若改过手工限值，应用预设会替换同名项目限值，可在编辑器撤销。
7. 点“选择 v2”切至 v1，点“载入草稿”，先看差异再保存、发布。新版本 v3 的工程摘要应与 v1 一致，v2 继续保留。Runner 固定使用已装载的快照。要换版需显式导出并装载新的运行包。

| 分组 | 测试项 | 参数 | DC5 下限 / 上限 | DC12 下限 / 上限 |
| --- | --- | ---: | --- | --- |
| setup | 加载 | 1 | 1 / 1 A | 1 / 1 A |
| main | 输出电压 | 0 | 4.95 / 5.05 V | 11.90 / 12.10 V |
| main | 纹波 | 128 | 0 / 0.10 V | 0 / 0.12 V |
| cleanup | 加载 | 0 | 0 / 0 A | 0 / 0 A |

### 台架、接线与设备脚本

新增的 `lab.json` 和 JS 一起保存、发布、核验。只有使用台架的工程才需要这个文件。可在“台架”页编辑 JSON，属性名区分大小写。示例生成逻辑见 [LabPlan](../src/Ate.Engine/Scripts/LabPlan.cs)。

| 配置 | 使用方式 |
| --- | --- |
| Product、Nominal、Resistance | 当前产品、空载电压和等效内阻。示例模型按空载电压减去电流乘以内阻求输出 |
| FaultStation、UnseatedStation | 填 A 至 D 之一或空字符串。故障站额外增加 0.15 Ω 内阻及纹波。未就位站读取工装为 0，加载抛出异常 |
| Routes | 最多 16 个角色。Role 指向 Driver 函数、Channel 通道、Resource 资源和 Unit 原始单位。电压表 OUT 读取负载端，IN 读取空载值 |
| Library | 最多 64 个测试项。Name 引用 Role、Command、Method、Unit，Min 和 Max 限定输入参数 |
| Sequence | 最多 64 项。Item 指向库名称，Argument 是输入，Low 和 High 是当前判定范围，Group 用于子流程，Enabled 控制执行 |
| Products | 最多 32 套规格。Limits 按测试项名给出 Low 和 High。点套用后复制进步骤，运行以已写入步骤的实值为准 |

同一应用内，同名 Resource 串行调用驱动，名称中的 `{station}` 替换为工位号。各工位的模拟设备状态仍各自独立，共享的是访问时段。驱动在持有资源期间若命中断点，其他请求会等待或超时。求值、波形写入和生成下一项时已经释放仪器。不会跨独立的桌面应用实例协调。

- [驱动例程](../src/Ate.Studio/Scripts/Example/devices.js) 按配置调用 `driver(command, argument, station, route, dut)`。可返回有限数值，或 `{value, samples, period}`。波形要求 2 至 1024 个有限数值，采样间隔为正数，单位秒。示例示波器接受 16 至 512 个样本。数据以小端 Float64 记录，界面预览每次运行首条波形。
- [测试项](../src/Ate.Studio/Scripts/Example/library.js) 的 `evaluate(item, raw, argument, samples)` 可以用数组计算峰峰值，无波形时 samples 为 null。可用单位为 A、V、mA、mV、W、mW、Hz、Ohm、% 和 count。identity 要求原始单位与输出单位相同。
- [流程](../src/Ate.Studio/Scripts/Example/recipe.js) 可调用 `yield* recipe("main")` 单独执行指定分组，也可手写 `yield test("读数","meter.read",0,"identity","V",4.95,5.05)`。图形编辑只更新台架，手写流程必须显式调用 recipe 才会执行编辑的序列。分组名没有特殊语义，异常或取消不保证执行 cleanup，宿主负责释放资源、回收模拟进程。不要把这些分组当作实体设备的安全清理逻辑。
- 调试器每次指定一个 JS 文件和一行。请选择可执行语句，空行、注释或未经过的分支可能不会暂停。“定位”选择输出中的首个可识别源码位置，无位置时使用输入行。暂停时显示局部基本类型和调用栈。每次暂停最多 3 分钟，调试步骤和引擎预算分别为 5 和 10 分钟。检查和执行入口都可能运行脚本顶层代码。

## 运行约束与追溯

- 仅对本地可信脚本开放。三个解释器独立，工位间和运行间不共享脚本状态。宿主没有提供 CLR 对象、网络、系统文件、串口或实机控制 API。每次运行的每个工位都有独立的 Windows 工作进程。进程以当前用户权限运行，不能用作不可信代码的安全沙箱。请勿将密钥或生产数据写入脚本。
- 一个文件最多 64 KiB。每次运行允许 1 至 64 个请求。超出时下一项记录执行错误。另设语句、递归、内存及调用时间约束，正常运行引擎上限 30 秒，单步上限 10 秒，工作进程单次响应等待上限 8 秒。取消后等待引擎退出。默认使用同步生成器。选择 SDK 1.0 可使用 async 函数按次等待设备操作，不支持异步生成器。
- 草稿调试使用 LiveDebug，独立于合格率及交付。发布版本记录在 `published/<工程名>/`，操作台使用 Simulation。工程名、版本和全部工程文件的摘要参与计划身份。已接纳的运行不热替换。源码在每批 `source/` 中保存，重开与本地交付会重新核对摘要。摘要用于检测内容差异，没有签名或身份认证。
- 编辑器的“保存全部”先准备全部文件，再逐个替换。替换失败时尝试回滚，未提供断电事务保证。发布使用单个版本文件，发生冲突需重载。历史中的源码、报表和本地数据包占用磁盘，不自动清理。
- 只验证脚本核心可用 `dotnet run --project tests/Ate.Checks -c Release -- --only-scripts`。大屏和窗口验证见 [README](../README.md)。

## 公共模块和工程资源

打开“文件 → 模块与资源”或按 Ctrl+Shift+N。在工程相对路径中填入文件名后点“添加文件”，保存时自动创建目录。也可填入以 / 结尾的目录，点“从磁盘导入副本”选择已有模块或资源，随后保存。导入按值复制，修改原件不会更新工程。

举例，在 assets/gain.json 写入 {"gain":2}，在 lib/signal.js 中编写下列函数。

~~~js
const cfg = require("../assets/gain.json");
module.exports = value => cfg.gain * value;
~~~

在 items.js 中用 `const scale = require("lib/signal.js");` 导入，按需要在 evaluate 中调用 `scale(raw)`。核对校准系数、单位与限值。点“检查依赖”查看引用行号，在“检查”和“仿真”验证结果后再保存、发布和导出。入口脚本之间的解释器互相独立，公共模块在同一解释器内仅初始化一次。

- 必须使用字符串字面量和完整扩展名。以 ./ 或 ../ 开头时相对引用方解析，否则从工程根目录解析。路径使用 /，禁止跳出工程、引用入口文件或使用循环依赖。JS 使用 module.exports 或 exports，JSON 返回解析后的数据，txt 与 csv 返回 UTF-8 文本。无 npm 或系统模块查找。
- 基础工程保留三个脚本和可选 lab.json。附加文件清单 ate.files.json 是相对路径组成的 JSON 数组，顺序对应附加文档次序。仅清单中的附加文件进入发布包。移动工程时复制整个工程目录，在目标工作区用目录名打开。
- 每个文件上限 64 KiB，最多 48 个附加文件，附加内容合计不超过 384 KiB。编辑时完成大小与路径检查，依赖检查覆盖所有已列入清单的文件。运行包包含所有源文件和资源的明文副本。

## 变量与表达式

在 Studio 按 Ctrl+Alt+V 打开可停靠的“变量”文档。“变量表”中输入名称、类型、作用域和表达式，点击类型按钮切换 number、boolean、text。选择工位后可先“求值”，再新增或更新选中行。在“步骤绑定”页选择测试项，填写参数、上下限和启用条件表达式，点“应用绑定”后保存全部。留空沿用序列中的值。禁用步骤始终跳过。绑定先于启动执行，每个工位根据实际序列号独立求值，测量记录使用求值后的参数与规格。

- `project` 作用域能读取 nominal、resistance。定义 number 变量 gain，表达式 `1 / 4`。
- `station` 继承工程变量，并有 station、stationIndex（A 至 D 对应 1 至 4）、serial。定义 number 变量 amps，表达式 `stationIndex * gain`。将“加载”的参数、上下限都绑定到 amps。
- `group:main` 由 main 及子组使用，继承工位变量。定义 boolean 变量 sample，表达式 `station != "C"`，将“纹波”的启用条件绑定到 sample。允许兄弟组同名，不允许遮蔽上级、重复或循环引用。使用分组作用域前先建立对应分组，改名或删除时一并调整引用。
- 入口函数中可通过冻结的 `vars` 读取工程及工位变量，如 `vars.amps`。该名称在配置变量或步骤绑定时保留，分组变量限对应的步骤绑定使用。

变量表最多 64 行。每个表达式最多 256 字符，支持括号、双引号字符串、有限数值、true 和 false、四则、取余、比较、同类型相等判定、逻辑运算、条件运算符及文本拼接。禁止隐式类型转换和函数调用，条件两侧都检查类型。加载台架时以四站样例预检，开始运行时按实际编号复核。

## 异步脚本 SDK 1.0

在 Studio 先填未使用的工程名，按 Ctrl+Alt+N 或点“文件 → 新建异步 SDK 工程”。已有多仪器工程可在 lab.json 顶层加入 `"SdkVersion": "1.0"`。未声明时沿用生成器，不支持的版本在检查工程或装载包时拒绝。所有请求交给同一仿真引擎处理。脚本工作进程没有直接控制真实设备的接口。

```js
async function flow(station, serial) {
    const meter = ate.device("meter");
    const result = await meter.read("read", 0, {
        label: "空载电压", low: 4.95, high: 5.05, timeoutMs: 1500, delayMs: 20
    });
    if (result.pass) await ate.sequence("main");
}
```

- 在 flow.js 逐次等待 `ate.device(role).read(command, argument, options)`，设备还提供 role、channel、unit。options 中 low、high 必填。item 默认 identity，unit 默认设备单位。timeoutMs 为 1 至 7500 毫秒，默认 5000，覆盖虚拟资源排队和操作。delayMs 为持有资源时的仿真等待，0 至 7500 毫秒。调试模式使用引擎调试时限，避免断点暂停触发设备超时。
- `await ate.run("输出电压", 0, {low: 4.95, high: 5.05})` 按库定义指定方法及单位，`await ate.sequence()` 顺次执行已启用序列并返回结果数组。单站同时只能有一个等待中的请求。判定超限时结果的 pass 为 false。设备异常或超时会结束本次测试并留下诊断。不要依赖 finally 调用设备，取消时宿主可能终止整个工作进程。
- 结果含 label、raw、value、low、high、unit、pass、verdict、waveform。波形为 null 或含只读 samples 和 period（秒）的对象。驱动可以返回数值或 `ate.waveform(value, samples, period)`，也可返回解析到这些值的 Promise。
- 在 items.js 使用 `ate.item("double", ({raw}) => raw * 2)` 注册测试算法，可接收 argument、waveform，返回有限数值或解析到有限数值的 Promise。identity 为保留名称。三个入口都能访问 ate.version、ate.station、ate.serial 及 ate.variables。脚本内部的异步运算限工作进程内可以完成的 Promise，不提供网络、定时器或外部 I/O。
- 参考[异步流程](../src/Ate.Studio/Scripts/Example/sdk-flow.js)和[自定义测试项](../src/Ate.Studio/Scripts/Example/sdk-items.js)。工程发布后，Runner 自带兼容 SDK 实现，运行无需开发端示例。
