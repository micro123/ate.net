# 用一个驱动支持多个型号和任意波信号源

适用于测试开发工程师和驱动作者。以下练习使用两个虚拟 UART 设备定义，均可直接导入 Studio。只需修改表单即可试跑、生成驱动和搭建流程。在本机目录中分别安装并授权 Studio、Runner 使用，详见[非标准设备上手](custom-devices.md)。

**先看命令是否可用，再看本型号允许的参数。** 高级型号的专属命令只授予明确列出的型号。普通型号也可以有不同频率上限、不同档位和不同复位初值。驱动和接口只有一份，型号由设备角色和工位选择。以下型号名称和数值只用于仿真。

## 练习一　增益盒的三个型号

打开「视图 → 驱动开发… → 导入类型」，选择 [gain-box.atedevice](../examples/devices/gain-box.atedevice)。点「生成驱动草稿」，在「方法调试」中切换型号。试跑「选择增益」时从下拉框选档位。切换型号会恢复该型号的试跑初值，并使旧的 Agent 共享和试跑审批失效。

| 仿真型号 | 增益档位 | 复位增益 | 采样率范围 | 扩展诊断 |
| --- | --- | --- | --- | --- |
| 基础 `basic` | 1、2、4 | 1 | 10 至 10000 Hz | 无 |
| 扩展 `extended` | 1、2、4、8 | 4 | 10 至 100000 Hz | 有 |
| 紧凑 `compact` | 2、4 | 2 | 10 至 2000 Hz | 无 |

### 新增普通型号

1. 点「定义类型」，在「系列型号」中添加 `secondary`，显示名称填「补充型号」，停用方法留空。首行决定新角色和新草稿的默认型号。
2. 在「型号参数限制」点「添加限制」，填写型号标识 `secondary`、方法名 `setGain`、可选数值 `2,4`、初值 `2`。若继承系列初值 1，生成时会提示值不在可选集合内。
3. 再加一行，方法 `setRate`，下限 10、上限 5000。上下限要成对填写。留空时继承原字段范围。
4. 点「另存类型…」保存一份 `.atedevice`，再生成驱动草稿。选择补充型号，应只见两档，列表没有「扩展诊断」。原脚本有手工修改时，生成前先另存旧草稿。
5. 若决定让新型号也具备诊断能力，在「动作与命令」的 `diagnose` 行把「专属型号」改为 `extended,secondary`。生成后分别选两个型号试跑。**清空此列会把方法改成共有方法。**

对应的专属命令定义如下。`OnlyOn` 也适用于读、写方法。型号的 `Disabled` 用于停用共有方法。同一个方法只能用一种规则。关断、开关状态核验和信号源必需的设定方法不能停用。

```json
{
  "Name": "diagnose",
  "Title": "扩展诊断",
  "Kind": "fixed",
  "Command": "DIAG",
  "OnlyOn": ["extended"]
}
```

一个字段的离散选项逐行填写「关联字段、逻辑数值、显示名称」。用 `Allowed` 指定其中的子集。`3` 在 1 到 8 之间，但不是合法档位。不同型号可以没有共同档位。型号限制只收窄原有定义，不能更换单位、精度或命令语义。当前行协议每条写命令接受一个数值，字符串参数、多参数联动及按型号切换编码需另行设计。

### 同一程序在两个工位运行

1. 将增益盒打包、安装并授权。新建空白设备工程，添加「可编程增益盒」，角色命名为 `amp`，默认型号选「扩展仿真」。
2. 依次添加「回读增益、选择增益、回读增益」。选择 2 倍，对第二个读数添加上下限均为 2 的判定。若希望所有示例型号均能运行，使用 2 或 4 倍，采样率选 10 至 2000 Hz。也可绑定单位相同的常量或直接扫描变量，所有扫描值都要落在允许集合内。
3. 打开「工位与仪器」，设置两个工位，为 `amp` 选择「每站独立」，一个用基础型号，一个用扩展型号。导出 `.atestations` 并应用。运行时第一站首读 1，第二站首读 4，设置后均读到 2。单方法调试每次都创建独立会话，连续写读请使用测试序列。
4. 将增益改为 8 倍，或在流程中加入「扩展诊断」。角色默认型号允许这个选择，基础型号工位会在接纳前拒绝。按提示核对工位、角色、型号和步骤。换用共同参数、停用该步骤或改配兼容的设备后再运行。条件分支也要预检。
5. 若两站实际使用同一个仿真资源，选「整机共用」，两站须使用同一角色、驱动、型号和连接配置。运行按整机分时调度。换站前确认输出关闭，重置模拟寄存器和驱动会话。关断失败会阻断这台资源的交接，其他独立资源可继续。

## 练习二　从 CSV 生成任意波并用示波器验证

1. 导入 [wave-generator.atedevice](../examples/devices/wave-generator.atedevice)，生成、检查、打包和授权。添加角色 `stim`，默认选择「扩展仿真」。再添加标准示波器 `scope`。基础型号只支持正弦，无波形选择与回读命令。
2. 在「设备角色」选 `stim`，点「管理任意波…」。选新槽 64，名称填「三角校准」。点「导入 CSV…」，选择 [triangle.csv](../examples/devices/triangle.csv)。预览应显示 4 点，最小 −1、最大 1，绿色线段从最后一个点回到首点。
3. 点「应用到工程」。回到测试序列，插入「选择波形」，在右侧选「64 · 三角校准」并应用参数。槽 0 是内置正弦。选波步骤仅接受本角色已有的固定槽号。单独在驱动开发窗口试选非零槽只能检查协议映射。
4. 按下表搭建程序。给「峰峰值」添加判定和报告。保存并发布后，运行包内有完整样本，即使移走 CSV 也能运行。

| 步骤 | 设置或检查 |
| --- | --- |
| 设置频率、设置峰峰值 | 1000 Hz、2 V |
| 选择波形、回读波形槽 | 选择 64，回读逻辑槽 64 |
| 开启输出、示波器采集 | CH1，直流耦合 DC，16 点，间隔 125 µs |
| 峰峰值、上下限判定 | 峰峰值 2 V，示波器主读数为最大绝对值 1 V |
| 关闭输出、再次采集 | 样本全部为 0 V |

预期一个周期的采样值为 `0, 0.5, 1, 0.5, 0, -0.5, -1, -0.5` V。16 点正好两周期。仿真每次采集从相位零开始，相邻点线性插值，最后一点和首点相连。样本乘以设定峰峰值的一半。CH2 另有二分之一衰减，AC 模式先扣除一周期均值。真实硬件的相位连续性、带宽、量化和保护不在本模型内。

### 画一条波形或修改已有波形

- 从工程波形列表选槽，点「载入」。点「新建」会使用空槽。新建时填写已占用的槽号会被拒绝。
- 输入点数，点「正弦」「三角」或「方波」生成草稿。拖动画布修改经过的点。方向键选择采样点，或填写从 0 开始的点序号，点「读取」，再输入归一值并点「写入」。最后点「应用到工程」。
- 替换已引用的波形会列出变化前后的点数、摘要和受影响的步骤，点「确认替换」后才生效。可撤销或重做。删除前需解除所有引用，包括已停用的步骤。跨角色改绑时，同一槽号必须对应相同的波形内容。若要换用其他内容，先改为正弦，再改角色和槽号。
- 配置只涉及本机仿真。示例用 `WMW0` 表示正弦，`WMW36` 至 `WMW99` 对应槽 1 至 64，`RMW` 回读后解码为逻辑槽号。此映射不能用来上传样本。没有向 FY3900 或 Pro 实机写入任意波的功能。

### CSV 约定和仿真上限

| 项目 | 要求 |
| --- | --- |
| 文件 | UTF-8，可带 BOM，最大 256 KiB。失败时保留原草稿，根据提示的行号修改后重试 |
| 单列 | 每行一个数值，可用首行 `value`。小数点用英文句点，支持科学计数法 |
| 双列 | 首行必须是 `index,value`，索引从 0 连续递增。请勿附加时间列、空行或公式 |
| 单周期 | 2 至 8192 个有限数值，范围 [−1, 1]。相位为序号除以点数，末尾不重复首点。导入不缩放或截断 |
| 容量 | 每个角色最多 64 槽，工程最多 65536 点，仍受工程文件大小限制。型号可进一步限制最高可选槽号 |

## SDK 和交付核对

在源码仓库根目录，使用已编译的 Studio 将定义导出到尚不存在的目录。详情见[声明文件说明](simplesharp-integration.md#从设备契约导出声明)。

```sh
dotnet build/managed/bin/Ate.Studio/release/Ate.Studio.dll --device-sdk examples/devices/gain-box.atedevice build/validation/gain-sdk
```

`ate-template.json` 的 `Operations` 列出全系列声明，包括专属名单 `OnlyOn`。`Models` 含逐型号的有效动作、范围、档位、初值和能力摘要，`Common` 给出所有型号可共用的动作和参数交集。没有共同输入的动作不会出现。初值不统一时不提供共同初值。公共接口声明仍包含所有方法，调用前需核对有效型号。

托管代码可直接引用 [Ate.DeviceSdk](../src/Ate.DeviceSdk/Ate.DeviceSdk.csproj)（.NET 10），无需引入图形界面、HTTP 或驱动宿主。下面是最小的型号声明示例。

```csharp
using Ate.DeviceSdk;

var family = new DeviceFamily(
    [new("setRate", 10, 100000, 0, Initial: 1000), new("diagnose", OnlyOn: ["extended"])],
    [new("basic", "基础", [], [new("setRate", 10, 10000)]), new("extended", "扩展", [], [])]);
var basic = family.Resolve("basic");
basic.Check("setRate", 10000);
bool canDiagnose = basic.Supports("diagnose"); // false
```

使用型号、离散选项或波形槽映射时，驱动草稿为第 5 版、设备包为第 3 版、运行包为 `ATE.NET/Visual/6`，工位连接包含型号覆盖时为第 3 版。旧文件无需转换。运行前核对两台机器都安装并授权相同驱动版本及摘要，工位文件需单独部署。

运行记录按调用保存实际型号、能力摘要，以及选波、回读和示波器采样时的激励角色、型号、槽号、波形摘要和开关状态。独立 `.atedata` 中可按工位和调用核对 `deviceModel`、`capabilitiesDigest`、`excitationRole`、`excitationModel`、`waveSlot`、`waveDigest`、`excitationEnabled` 和对应实测序列。原始周期表、CSV 路径和脚本不会随这些字段导出。原始工程快照保留周期表。

## 软件复验

在仓库根目录设置匹配的 `SIMPLESHARP_NATIVE_DIR`，按以下命令复验。声明导出检查需要 Python 3.11 以上、Node 和 TypeScript 5。

```sh
dotnet build Ate.slnx -c Release
checks=build/managed/bin/Ate.Checks/release/Ate.Checks.dll
dotnet "$checks" --driver-series
dotnet "$checks" --series-desktop
dotnet "$checks" --series-desktop --compact
python3 tools/validation/check-device-sdk.py
```

### 复验实际安装包

以下命令适用于 Linux x64，在仓库根目录执行。`SIMPLESHARP_NATIVE_DIR` 指向与源码匹配、包含 `libsimple_sharp_native.so` 的原生发布目录。为本次验证创建临时归档，`check-hosts.py` 会自动清理临时安装和模拟数据。

```sh
set -e
mkdir -p build/validation
packages=$(mktemp -d build/validation/hosts.XXXXXX)
checks=build/managed/bin/Ate.Checks/release/Ate.Checks.dll
for app in Ate.Studio Ate.Runner Ate.Runner.Headless
do
    dotnet publish "src/$app" -c Release -r linux-x64 --self-contained false \
        -p:SimpleSharpNativeDir="$SIMPLESHARP_NATIVE_DIR"
    python3 tools/deploy.py pack --app "$app" --rid linux-x64 --version series-verify --output "$packages"
done
python3 tools/validation/check-hosts.py --device-system --driver-series "$checks" "$packages"/*.zip
rm "$packages"/Ate.*-linux-x64.zip
rmdir "$packages"
```

**验收结论**　本机 Linux x64 Release 构建和 1280 × 1024、800 × 520 两组离屏操作通过。用表单加入第四个型号，验证不会继承扩展诊断命令。验证试跑、切换型号撤销共享、波形绘制、导入错误保留、删除保护、确认替换、撤销重做、重开和发布。导出检查覆盖 16 个内置模板和两个系列。

三个独立安装包通过清单及进程检查，删掉 SDK 或移除引擎对 SDK 的依赖均被拒绝。桌面和无界面 Runner 分别验证两条路径。共有程序使用一站基础型号、一站扩展型号，选波程序使用两站扩展型号共用一台虚拟信号源。第三种组合把选波程序中的一站改为基础型号，在占号前被拒绝。核对 AC、DC、关断后的逐点采样、换站复位、取消和隔离。卸载驱动后仍能核对归档和独立数据文件。原始截图、运行记录和临时包不随仓库提交。

未验证真实仪器、跨设备、其他操作系统或架构。本轮没有进行耐久测试。

设计和独立评审见[系列驱动设计](driver-sdk-and-waveforms.md)、[型号专属命令与参数](driver-sdk-options.md)及[评审记录](design-review-cycle.md#系列驱动和任意波独立评审)。
