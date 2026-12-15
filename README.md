# ATE.NET

基于 SimpleSharp 的原生桌面测试软件。当前版本提供四工位操作台，使用本机 TCP/SCPI 仿真。无需连接设备。界面、报告、波形和自动化场景均使用仿真数据，不能据此放行真实产品。

[产品设计与开发计划](docs/roadmap.md) · [主界面](src/Ate.Desktop/Views/OperatorConsole.gui) · [仿真执行](src/Ate.Desktop/SimulationBatch.cs) · [自动化验收](tests/Ate.Checks/Program.cs)

## 运行

使用支持 net10.0 的 .NET SDK 和 .NET 10 运行时。开发期默认与 GuiNet 源码仓库并列，可用 MSBuild 属性或环境变量 `SimpleSharpRoot` 指向 SimpleSharp 仓库根。首个验证基线为 GuiNet 的 `d45a4b77`。先按该仓库说明准备匹配的 Windows Release 原生库和依赖，默认取自其 `build/windows/Release`，可设置 `SimpleSharpNativeDir`。操作台与验收程序共用本项目的 `build/managed` 输出布局。

在本仓库根执行以下命令。第一条启动窗口版，第二条适用于全屏触控机。

```powershell
dotnet run --project src/Ate.Desktop -c Release
dotnet run --project src/Ate.Desktop -c Release -- --fullscreen
```

1. 确认顶部“仅仿真”标记。点按 A 至 D 行的序列号，使用屏幕键盘输入并确认。允许保留默认编号，拒绝空号、超长和同批重复号。
2. 左下角选择仿真情形，按钮文字表示当前模式。点“开始测试”冻结四个编号。A、B 共用一台仪表，C、D 各自独立。可点“取消测试”，等清理完成后再启动。
3. 程序 `scpi-voltage` v1 采集每路 256 点，采样间隔 100 μs，按 RMS ≤ 2.500 V 判定。正常模式预期三项合格、D 超限。断线模式预期 A、B 合格，C 异常且没有读数，D 超限。
4. 点“结果复核”优先查看超限工位，可切换 A 至 D，点“全波形”恢复全段视图。“报告目录”打开系统文件管理器。点“返回监控”继续操作，空闲时点“退出”关闭。
5. 修改编号、切换模式或再次启动会清空屏幕上的上批结果。每批在当前用户本地应用数据目录的 `Ate.Net/Simulation/<批次标识>/` 下保留独立记录。报告位于 `reports/<工位>/`，包含 JSON、CSV 和 HTML。点“历史”可按序列号、批次标识或本地日期（YYYY-MM-DD）筛选，切换步骤与日志。只读复核不会连接仪器。暂未自动清理，长期仿真需留意磁盘占用。

## 自动验证

```powershell
dotnet build Ate.slnx -c Release
dotnet run --project tests/Ate.Checks -c Release --no-build
dotnet run --project tests/Ate.Checks -c Release --no-build -- --win32
```

默认使用离屏窗口，`--win32` 使用真实 Win32 窗口。可在离屏命令后追加 `-- --capture`，在忽略的 `build/validation/` 生成界面截图。测试只删除自己新建的临时仿真批次，用户运行数据独立保存。

覆盖 800×480、1024×600、1280×720 逻辑尺寸，包括合成触摸事件、屏幕键盘输入和撤销、空号和重号、确认、正常及断线、取消、波形范围、按原始数据核对 RMS、工位切换、报告文件和仿真标识。部分校验用例直接设置编辑草稿。未验证实体触摸屏、扫码枪、厂商仪器、硬件同步、生产统计或实际工艺。
