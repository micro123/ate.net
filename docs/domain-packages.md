# 领域包的运行模块与桌面模块

[Visual/8 扩展指南](extension-roadmap.md)补充了纯方法库、领域工程模板和可选 Designer 工作区。

[本轮独立评审与复验条件](design-review-cycle.md#2-扩展体系)覆盖分角色装配、公开数据、历史及执行失败的边界。

## 目标与决策

测试工程师引用一份组件库，发布一份 `.atepkg`。同一运行包在无界面和桌面 Runner 上采用同一组判据、算法、流程和数据归档格式。宿主按角色从已核准的领域包安装文件。切换显示方式不改变发布摘要、测量结果或重放记录。

[可扩展宿主设计](extension-host-design.md)定义了能力和角色。本设计先完成现有组件体系的交付、装配和使用。每个领域包包含一份 `.atelib`，可选其引用的托管运行模块、结果控件和参数编辑器。一个产品可安装多个领域包。设备脚本的安装与授权、专用 GUI 自动化组件的核验及人工确认策略沿用现有流程，不从领域包隐式授予权限。

| 内容 | Studio | 桌面 Runner | Headless |
| --- | --- | --- | --- |
| Runtime 组件定义、公开类型、公式、流程模板、报告定义 | 有 | 有 | 有 |
| Runtime 托管算法和类型转换，按组件精确引用 | 按需 | 按需 | 按需 |
| Desktop 结果控件 Viewer | 按需 | 按需 | 无 |
| Desktop 参数编辑器 Designer | 按需 | 无 | 无 |

纯声明式库可以不带任何 DLL。封装在库中的组合模板、布局和字段绑定是可由无界面发布端验证的数据。宿主独立安装的桌面程序集负责绘制与编辑。运行端无需加载桌面代码即可读取完整的数据结构和视图绑定。

## 交付与加载

1. 发布者将一个已导出的组件库、匹配的算法登记和两个可选桌面入口打包成 `.atedomain`。包有版本化清单、固定路径及逐文件摘要。部署工具接受明确选定的可信文件，检查实际文件集合、大小、摘要、库依赖、算法身份及版本。内容摘要用于验证一致性，分发来源由部署者核准。
2. 部署工具按目标应用选择运行模块、查看模块和编辑模块，写入同一不可变安装版本，仍使用现有定位、切换与回滚。多包共同引用同一算法时复用同一映像。重复库 ID、依赖漂移、冲突的实现或缺少必需文件应在切换前失败。原有单独安装算法的方式继续可用。
3. Studio 从安装清单读取可引用的库，复用现有引用、升级评审和撤销路径。仅选择库、校验计划或打开运行包不执行扩展算法。项目和运行包都不能指定本机 DLL 路径。可执行模块仅从受信安装读取，并从经过校验的同一份字节加载。进程内扩展需要可信发布者。
4. 引擎保留通用视图匹配作为公开输出的最低显示能力。桌面按输出所属组件库的精确 ID、版本、摘要和节点定位 Viewer。控件接收当前已投影的公开值，列选择和可见窗口只约束显示。专用控件不能替代判定。用户可切回通用显示。供其他视图跟随选行的表格保留原交互。Studio 以同样的身份匹配 Designer，只替换支持的固定输入控件，新值仍经宿主的类型、单位、范围校验及撤销流程提交。
5. 未安装可选模块时直接使用通用控件。已登记模块损坏或创建失败时回到通用控件，并显示提示。必需算法的静态依赖错误阻止对应的发布或接纳。调用期失败按下表处理。部署工具对已损坏安装的定位仍应失败。无算法的只读历史按原有证据复核，不重算。

### 登记、激活与错误的归属

| 时机 | 已能核对的内容 | 失败时的行为 |
| --- | --- | --- |
| 安装和列目录 | [领域目录](../src/Ate.Engine/Components/DomainCatalog.cs)核对宿主角色、库身份和依赖。查看模板或检查元数据不等于已经构造工厂 | 安装文件或角色不对，部署检查不通过。已安装目录有误时显示目录诊断，不能把它当成其他版本的有效登记 |
| 发布或接纳前 | [执行依赖](../src/Ate.Engine/Components/ExtensionStore.cs)按启用节点检查登记、程序集实际字节、摘要、端口及静态声明。独立旧登记仍走原契约 | 可静态判断的必需依赖缺失或错配阻止相应发布或运行。缺少可选的桌面模块不改变判据 |
| 已接纳后的调用 | [实际执行](../src/Ate.Engine/Components/ExtensionExecution.cs)才创建入口、对照实例声明、构造算法和转换器并核对转换结果 | 即使摘要正确，构造或转换仍可失败。按原票记录本次尝试和执行错误，走既有清理、复核与签收策略，保持原编号和运行身份。不得隐式换版、切换算法或重新提交整批 |
| 桌面呈现与编辑 | 专用控件只在当前宿主角色和精确库身份匹配时生效。Studio 的参数编辑器只提供待校验的固定输入 | Viewer 不支持、创建或刷新失败，退回原公开值的通用视图。Designer 创建失败可用通用输入，读取已编辑的值失败时保留冲突提示，不能拿默认值代替用户提交 |

当前工厂在受信进程内执行。[桌面工厂](../src/Ate.Controls/DesktopDomains.cs)按模块摘要和契约缓存，不保证每个工位一个工厂。每个控件实例自行管理状态，解绑或换源后清除。执行模块按批次共享装载上下文，调用实例按次创建。不得用静态变量在工位之间传递测量、草稿或上次结论。进程内装载不提供对任意第三方代码的隔离。

## 设计评审

| 检查项 | 结论和约束 |
| --- | --- |
| 是否生成两份测试程序 | 共用原有运行包。用运行时目录关联组件来源，避免为显示偏好改变旧工程、旧包哈希或远程传输格式 |
| 能否让无界面端只跳过显示 | 安装阶段直接排除两类桌面程序集，Headless 的引用图保持无 GUI。执行所需的运行依赖不得降级 |
| 是否应在工程里携带扩展 DLL | 保留安装和工程的信任边界。工程锁定库及算法身份，安装记录锁定桌面实现。桌面代码不参与执行 |
| 是否会绕过操作员步骤 | 不改变运行准入。要求人工确认、控件交互或特定平台的工程仍按原有能力检查处理 |
| 旧工程或旧结果的显示 | 库锁不匹配时不借用同名新版本的代码。通用表格、字段、趋势和历史可独立使用 |
| 验收标准 | 一份谐波包分别安装到三个应用，验证文件集合、离屏编辑和显示、无界面执行、同包结果一致性、替换与回滚、损坏和缺件拒绝、无扩展历史回放。另测无 DLL 的库 |

评审决定沿用现有运行时和 GUI DSL，桌面控件作为已验证页面上的可选呈现层。首个实例为谐波分析。新算法继续走 `IAteExtension`，Viewer 提供谐波柱图，Designer 提供阶次编辑器。此项不涉及重新定义通用引擎调度或扩大远程调试支持范围。

## 测试工程师操作

### 选择已安装的领域包

1. 启动已经安装领域包的 Studio，打开一个可视化工程，进入「工程引用」。在「已安装领域包」下点需要的库。界面会把相应版本的依赖一同列入工程，组件出现在节点工具箱。原来的「添加引用」仍读取独立的 `.atelib`。
2. 选中已锁定的组件包，核对版本、摘要、公开输入输出、已安装的角色以及算法要求。已有不同版本时先检查影响再确认切换。引用和参数编辑都可撤销。安装新版本不会改写已经发布的工程快照。
3. 以谐波示例为例，打开 `Harmonics.atevis`，选中「谐波分析」。Studio 安装了 Designer 时，「最高阶次」显示数值步进控件，可以选择 2 至 32 阶。点「应用实例参数」提交，或用「恢复包默认参数」恢复。未安装专用编辑器时继续使用普通数值输入框。
4. 仿真或发布运行包。在配套的「分量明细」中移动鼠标，或点选柱子再按左右键，查看阶次、频率和有效值。点「通用视图」检查原始各行及相位，点「谐波柱图」返回。独立添加的表格初始保留通用显示。切换只影响当前控件，不写回工程。
5. 回看 Headless 的归档时，桌面按归档工程锁定的库寻找查看模块。没有安装对应版本时可直接用表格和其他通用控件查看已保存的公开结果。要重跑测试或重新计算，仍须具备原算法及执行条件。

### 部署一个包

下列命令在 ate.net 仓库根目录执行，示例使用 Linux x64。`dist/` 表示已经准备好的应用 ZIP、`.atedomain` 和示例工程目录。`install/`、`packages/` 和 `runs/` 是使用者自己选择的安装、发布和运行目录。每个应用使用独立的安装目录。安装时显式列出本次需要的**全部**领域包和其他可选组件，多次使用 `--domain` 可以同时安装多个库。

```sh
python3 tools/deploy.py install dist/Ate.Studio-linux-x64.zip install/studio --domain dist/Harmonics.atedomain
python3 tools/deploy.py install dist/Ate.Runner-linux-x64.zip install/runner --domain dist/Harmonics.atedomain
python3 tools/deploy.py install dist/Ate.Runner.Headless-linux-x64.zip install/headless --domain dist/Harmonics.atedomain

studio=$(python3 tools/deploy.py locate install/studio)
runner=$(python3 tools/deploy.py locate install/runner)
headless=$(python3 tools/deploy.py locate install/headless)
"$studio" --domains
"$runner" --domains
"$headless" --domains
"$studio" --publish-visual dist/Harmonics.atevis packages
"$runner" --run packages/Harmonics-v1.atepkg runs/desktop PART-A PART-B PART-C PART-D
"$headless" --run packages/Harmonics-v1.atepkg runs/headless PART-A PART-B PART-C PART-D
```

首次发布到空目录的版本为 v1。重复发布时使用 Studio 打印的新路径。在不同设备上运行时只需将已发布的同一份 `.atepkg` 交给目标 Runner，并提前在各目标安装对应的领域模块。通过远程调试接口传输程序仍受原有格式和调试能力限制。

- `locate` 校验活动版本及文件完整性，打印可执行文件路径。安装不会更新正在运行的进程，切换后重启应用。
- `--domains` 列出每个领域包的 ID、版本、标题、角色和组件摘要，检查所需的算法清单、程序集摘要和模块所实现的角色接口。检查只读取元数据。它不创建控件，也不会代替实际运行验收。
- `python3 tools/deploy.py rollback install/runner` 可以切回上一完整安装版本。先核对活动版本和业务数据，再启动输出的新路径。已经发布的测试程序、工位配置和归档独立保存。
- 组件包与运行包不携带扩展程序集。单独复制 `.atelib` 可以浏览定义，使用受管算法的组件需要目标端装有相应算法。`.atedomain` 用于受信软件部署，不作为 Runner 的测试输入。

### 给离线工位准备更小的交付包

安装程序可以直接接收完整的领域包。若现场要求拷贝到无界面工位的介质中也不含 GUI 程序集，在构建机从完整包一次导出对应内容。以下命令使用单独的输出文件，保留完整包供 Studio 使用。

```sh
python3 tools/deploy.py export-domain dist/Harmonics.atedomain dist/Harmonics-runtime.atedomain --app Ate.Runner.Headless
python3 tools/deploy.py export-domain dist/Harmonics.atedomain dist/Harmonics-viewer.atedomain --app Ate.Runner
```

在上面的安装命令里把 `--domain` 后的文件名换成对应版本即可。导出会先核对整个输入包，保留运行文件的原始字节，只删去目标不需要的模块并重新生成文件清单。重新安装与完整包中为本机选择的内容相同时，活动安装和回滚目标保持不变。域之间的依赖需一起交付。无需重新编译、重新发布测试程序或修改工程引用。

### 常见问题

| 表现 | 检查和处理 |
| --- | --- |
| 工程引用中找不到已安装的库 | 先运行 `locate` 和 `--domains`，确认启动的是新安装路径。核对组件包及依赖是否一起安装 |
| 只有表格，或仍显示普通参数输入 | 确认宿主角色、库摘要、节点和字段。表格如被其他视图引用为选行来源，保留原表格。专用控件加载失败后也会保留通用显示 |
| 安装时报依赖缺失 | 把依赖的 `.atedomain` 同时传给 `install`，核对版本及摘要。单次安装内每个库 ID 只允许一个版本 |
| 提示缺少算法或摘要不符 | 核对生产包所锁定的版本，使用原来批准的实现重新部署。不要直接覆盖已安装目录中的 DLL |
| 只安装了算法，却看不到领域包 | 旧的 `--extensions` 仅登记算法。要使用领域包目录和配套桌面模块，安装完整的 `.atedomain` |
| 设备工程要求人工确认或特定平台 | 按该测试程序的前置条件处理。分离显示模块不会消除硬件、人员或操作系统要求 |

## 扩展开发与构建

### 纯声明式组件

从 Studio 导出组件包后即可封装。将导出的库保留为原始文件，避免修改其中的 JSON 编码或摘要。下例仅适用于不含托管算法的组件库。

```sh
python3 tools/deploy.py pack-domain Meter.atelib Meter.atedomain
```

已有的 `OutputType` 定义数据结构、公开字段、单位和限值，`ViewTemplate` 组合基础视图，`ViewContract` 校验兼容性。自定义视图可以绑定字段、表格行和通道。库内声明的模板由本地 GUI DSL 生成布局，运行包不提供任意 CLR 类型名或代码路径。

### 带算法和桌面模块的示例

使用 .NET 10 及项目已有的 GuiNet 构建环境。下面的 `build/output/domain-example` 是可自行选择的空输出目录。`--extensions` 指向仅含本库引用的已登记算法文件的目录。如果没有托管算法可省略。`--viewer` 和 `--designer` 可各自省略。

```sh
dotnet build src/Ate.Harmonics -c Release
dotnet build src/Ate.Harmonics.Viewer -c Release
dotnet build src/Ate.Harmonics.Designer -c Release
out=build/output/domain-example
bin=build/managed/bin
dotnet "$bin/Ate.Harmonics/release/Ate.Harmonics.dll" --stage "$out"
python3 tools/deploy.py pack-domain "$out/Harmonics.atelib" "$out/Harmonics.atedomain" \
    --extensions "$out/extensions" \
    --viewer "$bin/Ate.Harmonics.Viewer/release/Ate.Harmonics.Viewer.dll" \
    --designer "$bin/Ate.Harmonics.Designer/release/Ate.Harmonics.Designer.dll"
```

运行模块示例也可以用 PCS 检测目录。现有 PCS 工作区保持原状，以下命令封装声明、配套模板和算法。

```sh
dotnet build src/Ate.Pcs.Analysis -c Release
dotnet build/managed/bin/Ate.Pcs.Analysis/release/Ate.Pcs.Analysis.dll --stage build/output/pcs
python3 tools/deploy.py pack-domain build/output/pcs/PCS.atelib build/output/pcs/PCS.atedomain \
    --extensions build/output/pcs/extensions
```

### 公开接口与依赖方向

| 文件和入口 | 开发约定 |
| --- | --- |
| [运行算法](../src/Ate.Engine/Components/ExtensionContracts.cs) | `IAteExtension`、`IExtensionType` 使用已有端口与转换契约。运行程序集独立于 Studio、Runner 和图形控件。已发布的算法变更须更新锁定版本或按现有升级流程处理 |
| [查看模块](../src/Ate.Controls/DesktopDomains.cs) | 独立 DLL 实现 `IDomainViewer.Create`。宿主传入节点、输出、字段路径、公开类型和列选择。返回 `DomainView`，包含名称、控件和刷新回调。不匹配返回 `null` |
| [参数编辑模块](../src/Ate.Controls/DesktopDomains.cs) | 单独的 DLL 实现 `IDomainDesigner.Create`。根据节点和固定输入键返回 `DomainEditor`。用户修改时通知宿主，提交时返回 `TestValue`。不支持的输入返回 `null` |
| [谐波查看实例](../src/Ate.Harmonics.Viewer/HarmonicViewer.cs) | 示例只读已投影的频谱表，不引用算法程序集，也不重新计算判定 |
| [阶次编辑实例](../src/Ate.Harmonics.Designer/HarmonicEditor.cs) | 示例返还带 `count` 单位的整数。用宿主的提交命令校验范围和记录撤销 |

桌面程序集只能引用宿主共享的 `Ate.Controls`、`Ate.Engine`、`SimpleSharp.Gui`、`SimpleSharp.TestEngine`、`SimpleSharp.Core` 及 .NET 框架。每种角色的 DLL 有一个公开、可无参构造的对应入口。每个宿主进程按需创建并缓存工厂。控件是每个视图或参数各自的实例。扩展代码在宿主进程中运行，应只部署可信实现，避免长时间占用 UI 线程。

### 文件和兼容性

```text
Harmonics.atedomain
├── manifest.json                      ATE.NET/Domain/1
├── Runtime/library.atelib             一份导出的组件库
├── Runtime/extensions/<摘要>.ateext   可选的算法登记
├── Runtime/extensions/<摘要>.dll      对应托管算法
├── Desktop/Viewer.dll                 可选
└── Desktop/Designer.dll               可选
```

`deploy.py` 先核对完整的输入包，再根据目标应用生成 `domains/installed.json` 和所选模块。算法进入既有 `extensions` 目录。版本切换以应用和选中文件的摘要为准。只改变桌面控件不需要为 Headless 部署新的运行内容。应用安装校验覆盖角色文件集合。组件库和项目保持原来的版本与序列化格式。

已安装领域包的算法需要实现运行接口，且不得直接依赖 GUI、Studio 或桌面 Runner 程序集。发布和执行前由宿主检查所需模块的接口元数据与已知直接依赖。实际构造及执行仍需单独验证。桌面加载时按精确库身份匹配已核准实现，角色和导出入口分别校验。`pack-domain` 和 `install` 在任何平台仅做文件和清单核对，不执行目标程序集。部署后再在对应平台运行 `--domains` 核对托管契约，并做实际的执行或显示检查。当前版本每个库最多提供一个 Viewer 工厂和一个 Designer 工厂，每个工厂可以支持多个控件。暂未提供携带任意第三方私有依赖或原生二进制的接口。

## 验收与复现

在 Linux x64 源码工作区准备好 .NET 10 运行时和可构建该解决方案的 SDK。将下面的 `<native-debug>`、`<native-release>` 替换为匹配的 GuiNet 原生库目录。以下脚本复用仓库的构建目录。只验证本机时可省略后两次交叉发布及两个 `--cross-rid` 参数。

```sh
export SIMPLESHARP_NATIVE_DIR='<native-debug>'
native_release='<native-release>'
dotnet build Ate.slnx -c Debug
dotnet build Ate.slnx -c Release
for app in Ate.Studio Ate.Runner Ate.Runner.Headless
do
    dotnet publish "src/$app" -c Release -r linux-x64 --self-contained false \
        -p:SimpleSharpNativeDir="$native_release"
done
dotnet publish src/Ate.Runner.Headless -c Release -r linux-arm64 --self-contained false
dotnet publish src/Ate.Runner.Headless -c Release -r win-x64 --self-contained false
python3 tools/validation/check-domains.py --capture --cross-rid linux-arm64 --cross-rid win-x64
```

[跨宿主验证](../tools/validation/check-domains.py)使用临时安装、仿真工件和独立归档。[离屏检查](../tests/Ate.Checks/DomainChecks.cs)直接读取该次 Headless 归档，用已安装的查看模块复核。常规回归还可逐项运行 `dotnet build/managed/bin/Ate.Checks/debug/Ate.Checks.dll --extensions`，把末尾参数替换为 `--components`、`--private-outputs`、`--library-ui`、`--outputs`、`--pages`、`--designer`、`--runner-core` 或 `--inspections`。

| 场景 | 结果 |
| --- | --- |
| Linux x64 三个独立宿主 | 分角色安装、离线导出、重复安装、定位和回滚通过。只改编辑器不改变两个 Runner 的安装身份 |
| 运行包与证据 | 使用相同工程和登记算法，有无桌面扩展发布的运行包逐字节相同。两种 Runner 对四个仿真工位的计划摘要、输入、判定、频谱、总谐波失真和算法身份一致 |
| 编辑与显示 | 离屏验证引用、模板预览读数、步进编辑、应用和撤销。缺少编辑器时保留普通输入和范围检查。验证柱图点选、通用表格切换、按行定位、联动选行、无数据清空及损坏控件回退。回放过程未加载算法 |
| 纯声明式与多包 | 两个带依赖的纯声明式库不带扩展 DLL 即可发布并运行。负载扫描用例按预期在 D 工位判为超限。PCS 与谐波运行模块可同时安装和核验 |
| 错误处理 | 拒绝缺依赖、重复包、相同版本不同实现、篡改和多余条目。误装的桌面入口经自检检出。运行算法直接依赖桌面模块时核验和发布失败。无必需算法时运行被拒绝 |
| Windows x64 与 Linux ARM64 | 交叉发布 Headless，检查包、安装文件和定位通过。仅在 Linux x64 检查文件，未在这两种目标系统执行 |

本次检查未连接实际仪器，未做耐久测试。验收临时安装、原始日志与截图不随仓库保存。
