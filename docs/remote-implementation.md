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

## 复验

在仓库根目录构建 `dotnet build Ate.slnx`，设置 GUI 所需的原生库路径后运行 `dotnet build/managed/bin/Ate.Checks/debug/Ate.Checks.dll <选项>`。下表只记录实际覆盖的环境。原始轨迹和临时数据不随仓库保存。

|选项|场景与边界|
|---|---|
|`--runner-core`|Linux x64 的独立进程。前台等待输入时查询和退出、目录别名互斥、重启身份、无效扫码与放弃准备、无界面整批仿真。|
|`--stations`、`--operator`、`--monitor`|现有动态工位、操作台及监视回归。GUI 采用离屏后端。|

尚未将跨平台互通、实际仪器运行或长期运行列为通过。
