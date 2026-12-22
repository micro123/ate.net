# 用本机 HTTP 连接 Studio MCP

支持 [Streamable HTTP](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http) 的独立客户端可以按 URL 接入。Studio 启动并管理可选的 `Ate.Studio.Mcp.Http` 进程。默认不监听端口。客户端也可以继续用 stdio 启动 `Ate.Studio.Mcp`。两种方式共用[工具定义](../src/Ate.Studio.Mcp/StudioTools.cs)、[工作流参数](../src/Ate.Studio.Mcp/WorkflowSchema.cs)和 [Studio 授权检查](../src/Ate.Studio/Collaboration/StudioShare.cs)。

查看测试程序的资源或提议调整占用块时，请从已打开的工程进入[测试程序的资源与占用块](studio-mcp-workflow.md#测试程序的资源与占用块)，使用单独授权和临时令牌。下述一键启动只开放工作流工具。

## 一键启动工作流

1. 在 Studio 空白页点 **新建并启动 MCP**。工具栏的 **启动 MCP** 和「文件」菜单的「新建工作流并启动本机 MCP」也可使用。Studio 新建采用「标准与规格书」模板的空白工作流，不加载工程、来源或草稿。自选模板可在「文件」菜单的「测试工作流」中点「新建并启动 MCP」。已有工作流请点「继续工作流」，选好记录后，在「标准来源」或「MCP 工具」点「启动本机 MCP」。
2. 等待「本机 MCP 已就绪」。在同一台机器上的客户端选择 Streamable HTTP，填入 `http://127.0.0.1:7463/mcp`。不需要令牌或连接批准。Codex 用户可直接点「复制 Codex 配置」，用以下两行替换旧的同名配置段，移除之前的 `bearer_token_env_var`。

```toml
[mcp_servers.ate_studio]
url = "http://127.0.0.1:7463/mcp"
```

3. 客户端列举或调用工具后，Studio 显示「客户端已连接」。把原件交给独立 Agent，先让它读取 `ate_context`、`ate_workflow_read`、`ate_workflow_guide`，按 [工作流说明](workflow-tools.md)登记来源并提交草稿。条款、流程及生成申请仍要在 Studio 审核。此模式没有运行工程、驱动、仪器和数据选区权限。
4. 在 MCP 页点「停止 MCP」，或退出、切换工作流。手工保存来源或换版也会停止服务。客户端断开不停止监听。下次手动开启后可沿用地址，刷新工具列表并重新获取上下文。

本机开发模式只监听 IPv4 回环地址，固定端口为 7463。端口冲突时提示失败，释放端口后在原工作流重试即可。启动期间，**本机其他进程也能读取当前工作流、提交草稿和申请预览**。该模式不设 15 分钟倒计时，`ate_context` 返回 `development: true`，不含 `expires`。每次会话最多 128 个不同的工作流写操作。需要限制权限时使用高级连接。

## 高级连接

1. 在 Studio 选定要分享的对象和权限。一次共享只选一种传输和一个范围。

   | 对象 | 入口 | 可用范围举例 |
   | --- | --- | --- |
   | [测试工作流](workflow-tools.md) | 文件 → 测试工作流 → 新建或继续 → MCP 工具 → 高级连接 | 只读核对、提交流程、登记来源并提交条款与流程 |
   | [可视化工程](studio-mcp-workflow.md) | 视图 → Agent 协作 | 只读结构、提案、仿真请求或结果明细 |
   | 驱动草稿 | 驱动编辑器 → Agent 协作 | 补齐或替换所选方法，申请虚拟 UART 探测 |
   | 测试数据 | 数据分析窗口 → 选区 → 共享选区 | 仅统计、仅趋势图、仅事件或显式授权原始点 |

2. 点「启用本机 HTTP」。默认地址为 `http://127.0.0.1:7463/mcp`。如需同时共享其他窗口，请选不同端口。可填 1024 到 65535，填 0 由系统分配。以启动成功后面板显示的完整地址为准。
3. **先复制地址或配置，再复制令牌。** 在独立客户端选择 Streamable HTTP，把地址填入 URL，将令牌填入受保护的 Bearer 凭据栏。客户端应在每个 POST 中发送 `Authorization: Bearer <token>`，其中 `<token>` 用本次令牌替换。专用 Bearer 输入框通常只需输入令牌本身。使用后清理剪贴板及历史。请勿把令牌放入 URL、命令行、工程、提示词或截图。
4. 让客户端列举工具。回到原窗口核对范围，点「批准工作流连接」或相应面板的批准按钮。仅启动适配器、发现协议或初始化均不会释放工具。首次列举最多等待 30 秒。若列表仍为空，批准后刷新客户端。
5. 用 `ate_context` 核对工具、版本和到期时间。工作流可继续调用 `ate_workflow_guide` 和 `ate_workflow_task`。可按[温度计练习](workflow-tools.md#用独立客户端做一次完整练习)验证审核、两条流程和工程导出。
6. 用完在 Studio 停止共享。HTTP 客户端退出或单次连接关闭不会主动撤销，授权期间可重连。选择范围后最长 15 分钟，关闭、到期或重新共享后旧令牌失效。使用同一端口时可以保留配置中的 URL，需更新凭据并重新批准。stdio 子进程断开则结束该次共享。

每次共享只发放一份凭据。任何持有这份凭据的进程都使用同一授权和操作记录，请只交给一个可信的本机客户端。HTTP 不区分共用令牌的用户。不通过网络转发端口，也不要在远程执行环境中把本机地址当成 Studio 所在机器。客户端可能把获准内容发送给外部模型。工作流原件仍由独立客户端处理，Studio 不接入模型。

### 使用令牌的 Codex CLI 配置

点「复制 Codex 配置」，把下面形式的 TOML 合并进本地配置。已有同名表时更新该表。若使用自选端口，以 Studio 复制的地址为准。参见 [Codex MCP 配置](https://learn.chatgpt.com/docs/extend/mcp?surface=cli)和[配置项参考](https://learn.chatgpt.com/docs/config-file/config-reference)。

```toml
[mcp_servers.ate_studio]
url = "http://127.0.0.1:7463/mcp"
bearer_token_env_var = "ATE_STUDIO_MCP_TOKEN"
startup_timeout_sec = 40
```

配置只包含环境变量名。在 PowerShell 7 中运行下列命令，在隐藏输入提示中粘贴本次令牌。只在专用的客户端进程环境中使用，不要把它写入个人配置脚本。已运行的其他进程不会读取这个终端中新设的变量。

```powershell
$env:ATE_STUDIO_MCP_TOKEN = Read-Host "Studio MCP token" -MaskInput
try {
    codex
} finally {
    Remove-Item -LiteralPath Env:ATE_STUDIO_MCP_TOKEN -ErrorAction SilentlyContinue
}
```

回到 Studio 批准。可在客户端查看 MCP 工具清单。不要在对话中提供令牌。不需要调用模型即可进行下述独立接入检查。

## Python 只读检查

已安装 Python MCP SDK 的环境可直接运行[只读检查](../tools/validation/check-studio-mcp-http.py)。脚本只向 `127.0.0.1` 发请求，不读取原件，不提交草稿或执行工程。本机开发模式直接运行以下命令。

```powershell
python3 -B tools/validation/check-studio-mcp-http.py --development
```

使用高级连接时，将端口替换为面板显示的值，按提示粘贴令牌，再在 Studio 批准。

```powershell
python3 -B tools/validation/check-studio-mcp-http.py --port 7463
```

输出包含协议版本和工具数。直流电源与温度计模板在完整工作流授权时各有 17 个工具。只读授权和没有配方的模板会减少可用工具。

## 工作方式与排障

- [HTTP 适配器](../src/Ate.Studio.Mcp.Http/Program.cs)使用官方 C# SDK 2.5.0 的[无会话模式](https://csharp.sdk.modelcontextprotocol.io/v2/concepts/stateless/stateless.html)。主目标 `2026-07-28` 支持直接请求和 `server/discover`，兼容 [`2025-11-25` 初始化流程](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports)。仅提供 POST `/mcp`，不提供旧式 `/sse` 或 GET 长连接。
- HTTP 仅绑定 IPv4 回环接口，未启用 TLS、跨站浏览器访问、OAuth 或局域网共享。Studio 通过私有子进程输入指定连接方式，经限同用户命名管道接收工具请求。业务版本、操作记录、审批与执行始终在原 Studio 窗口。
- 单次请求中断后，可在有效授权内按原 `operation` 查询，或重试完全相同的操作。同号不同内容会被拒绝。主动停止已提交的仿真需使用 `ate_cancel` 或本机停止操作。退出 HTTP 客户端不会自动取消任务。
- **无法启动**　检查是否安装同一构建的 HTTP 组件及 ASP.NET Core 10 运行时。开发模式下请释放 7463 后重试。只有高级连接能指定其他端口或填 0。
- **401 或 403**　核对当前令牌、精确地址及客户端发出的 Host、Origin。地址不要替换为 localhost 或机器名。令牌只可从面板复制一次，遗失后重新共享。
- **400 或 405**　请选 Streamable HTTP。现代请求的协议版本、方法、工具名头需与正文一致。只用 GET 打开地址会收到 405。
- **413 或 REQUEST_TOO_LARGE**　HTTP 请求体上限 512 KiB。Studio 管道中的单个序列化消息上限 256 KiB。减少单次提交的条目或摘录长度，再读取当前修订号后提交。

## 构建与复验

在仓库根目录执行。使用现有托管构建目录，运行离屏和仿真检查前将 `SIMPLESHARP_NATIVE_DIR` 指向匹配的 SimpleSharp 原生库。直接运行 `dotnet run --project src/Ate.Studio -c Release` 时也会构建相邻的 HTTP 适配器，点击启动按钮后才会运行它。使用 HTTP 需要 ASP.NET Core 10 运行时。

Windows x64 的发布命令见[工作流说明](workflow-tools.md#运行和复验)。标准 Studio 包不包含可选适配器。需要 HTTP 时单独发布适配器，保留原发布目录结构，或将适配器完整发布目录放入 Studio 程序目录下的 `Ate.Studio.Mcp.Http/`。不需要单独运行 HTTP 可执行文件。

```powershell
dotnet build Ate.slnx -c Debug -m:4
$checks = "build/managed/bin/Ate.Checks/debug/Ate.Checks.dll"
$http = "build/managed/bin/Ate.Studio.Mcp.Http/debug/Ate.Studio.Mcp.Http.exe"
dotnet $checks --studio-mcp-http $http
dotnet $checks --studio-mcp-http-ui
dotnet $checks --workflow-temperature-http $http examples/workflows/temperature-comparison.json examples/workflows/temperature-spec.txt --studio
```

如需复现独立客户端检查，分别准备 Python 3.11 以上及 MCP SDK，或本机 Codex CLI。桌面、Python 和 Codex 检查均使用临时数据，覆盖一键启动和带令牌连接。请先停止其他占用 7463 的监听服务，逐项执行。Codex 检查将配置写入临时用户目录，调用 [`mcpServerStatus/list`](https://learn.chatgpt.com/docs/app-server) 发现工具，不创建对话。

```powershell
dotnet $checks --studio-mcp-http-python $http
dotnet $checks --studio-mcp-http-codex $http (Get-Command codex.exe).Source
```

Windows x64 本机复验通过。覆盖两代协议、错误请求、待批准、并发重试、同一地址重新授权、端口占用、到期与父通道结束，以及工作流、工程仿真、驱动方法、选区统计与图像授权。Python MCP SDK 1.30.0 验证工具发现、上下文与工作流指南。Codex CLI 验证配置及工具发现。温度计示例输出 `zero Pass` 和预设超限的 `hot Fail`。未使用外部模型、真实国标原件或仪器，没有进行跨机验收。原始过程文件不随仓库保存。
