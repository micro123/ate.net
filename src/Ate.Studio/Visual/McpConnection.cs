using System.Globalization;
using Ate.Collaboration;
using SimpleSharp.Gui.Controls;

namespace Ate;

// Reuse the same connection controls for workflow, project, data and driver grants.
internal static class McpConnection
{
    internal sealed class CopyBox : TextBox
    {
        internal bool Copy(string text) => TryCopyText(text);
    }

    internal static string ClientConfig(string url,bool development=false) => development ? $"""
        [mcp_servers.ate_studio]
        url = "{url}"
        """ : $"""
        [mcp_servers.ate_studio]
        url = "{url}"
        bearer_token_env_var = "ATE_STUDIO_MCP_TOKEN"
        startup_timeout_sec = 40
        """;

    internal static Panel Http(StudioShare session,Func<string,Action,Button> button)
    {
        var group=new Panel {Spacing=8};
        TextBlock Note(string text) => new() {Text=text,Wrap=true,FontSize=14};
        var status=Note("");
        status.Visible=false;
        void Tell(string text)
        {
            status.Text=text;
            status.Visible=true;
        }
        if (session.Http is not { } http)
        {
            var port=new TextBox {Text=StudioLink.DefaultHttpPort.ToString(CultureInfo.InvariantCulture),
                Height=36,AccessibleName="HTTP 端口"};
            var launch=button("启用本机 HTTP",() =>
            {
                if (!int.TryParse(port.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var number) ||
                    !StudioLink.ValidPort(number))
                { Tell("请输入 1024 至 65535 之间的端口，或填 0 自动分配。"); return; }
                try { session.StartHttp(number); }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                { Tell(e.Message); }
            });
            var row=new Grid {ColumnSpec="90,*",ColumnSpacing=8};
            Grid.SetColumn(launch,1);
            row.Add(port,launch);
            group.Add(Note("HTTP 端口    ·    只监听 127.0.0.1，填 0 自动分配。"),row,status);
            return group;
        }
        if (http.Url is not string url) return group.Add(Note("正在启动本机 HTTP 适配器…"));
        var address=new CopyBox {Text=url,Height=36,IsReadOnly=true,AccessibleName="HTTP MCP 地址"};
        void Copy(string text,string what) => Tell(address.Copy(text)?"已复制"+what+"。":"无法写入剪贴板，请重试。");
        var config=button("复制 Codex 配置",()=>Copy(ClientConfig(url,http.Development),"Codex 配置"));
        var rowCopy=new Grid {ColumnSpec="*,*",ColumnSpacing=8};
        Grid.SetColumn(config,1);
        rowCopy.Add(button("复制地址",()=>Copy(url,"地址")),config);
        group.Add(address,rowCopy);
        if (!http.Development && !session.Approved)
        {
            group.Add(Note("先复制地址或配置，再复制令牌。客户端请选择 Streamable HTTP，使用 Bearer 认证。Codex 从 ATE_STUDIO_MCP_TOKEN 读取令牌。"));
            if (http.CanCopy)
            {
                Button? copy=null;
                copy=button("复制令牌（仅一次）",() =>
                {
                    try
                    {
                        http.CopyOnce(address.Copy);
                        copy!.IsEnabled=false;
                        copy.Text="令牌已复制";
                        Tell("请立即填入客户端，随后清理剪贴板与历史记录。");
                    }
                    catch (InvalidOperationException e) { Tell(e.Message); }
                });
                group.Add(copy,Note("令牌等同于本次权限。请只交给一个受信任的本机客户端，勿粘贴进对话。"));
            }
            else group.Add(Note("令牌已复制。如需新令牌，请停止共享并重新启用 HTTP。"));
        }
        group.Add(status);
        return group;
    }
}
