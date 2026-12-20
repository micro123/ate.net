using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Ate.Collaboration;

// Studio owns the child and its lifetime. Never start an executable found by
// searching the current working directory or PATH on behalf of the user.
internal sealed class StudioHttp
{
    private readonly Guid _proof = Guid.NewGuid();
    private readonly int _requested;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _token;
    private volatile int _port;
    internal string? Url => _port>0 ? StudioLink.HttpOrigin(_port)+"/mcp" : null;
    internal bool CanCopy => Url!=null && Volatile.Read(ref _token)!=null;
    internal bool Development { get; }
    internal string? Error { get; private set; }
    internal Task Completion { get; }

    internal static string? Locate(string directory,string adapter)
    {
        string file=OperatingSystem.IsWindows()?adapter+".exe":adapter;
        var layout=new DirectoryInfo(directory);
        string local=Path.Combine(layout.FullName,file);
        if (File.Exists(local)) return local;
        var nested=Path.Combine(layout.FullName,adapter,file);
        if (File.Exists(nested)) return nested;
        if (layout.Parent is {Name:"Ate.Studio" or "Ate.Checks",Parent:{ } root})
        {
            string sibling=Path.Combine(root.FullName,adapter,layout.Name,file);
            if (File.Exists(sibling)) return sibling;
        }
        return null;
    }

    internal StudioHttp(Guid instance,DateTimeOffset expiry,int port,CancellationTokenSource stop,string? executable,bool development)
    {
        if (!StudioLink.ValidPort(port))
            throw new InvalidOperationException("端口范围为 1024 至 65535，填 0 可自动分配。");
        executable ??= Locate(AppContext.BaseDirectory,"Ate.Studio.Mcp.Http")
            ?? throw new InvalidOperationException("未找到配套的 Ate.Studio.Mcp.Http。请安装 HTTP 适配器，或改用 stdio。");
        var start=new ProcessStartInfo(Path.GetFullPath(executable))
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            WorkingDirectory=Path.GetDirectoryName(Path.GetFullPath(executable))!
        };
        start.Environment.Clear();
        foreach (var key in new[] {"SystemRoot","TEMP","TMP","DOTNET_ROOT","HOME","LOCALAPPDATA"})
            if (Environment.GetEnvironmentVariable(key) is string value) start.Environment[key]=value;
        _requested=port;
        Development=development;
        byte[]? hash=null;
        if (!development)
        {
            _token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            hash=SHA256.HashData(Encoding.ASCII.GetBytes(_token));
        }
        var bootstrap=new HttpBootstrap(instance,_proof,port,hash,development?null:expiry,development);
        var child=Process.Start(start) ?? throw new IOException("无法启动本机 HTTP 适配器。");
        Completion=Watch(child,bootstrap,stop);
    }

    // Do not put the secret in the view tree, logs, a copied config or process arguments.
    internal void CopyOnce(Func<string,bool> copy)
    {
        if (Url==null || Interlocked.Exchange(ref _token,null) is not string token)
            throw new InvalidOperationException("令牌不可用。需要新令牌时请停止共享并重新启用 HTTP。");
        if (copy(token)) return;
        if (!Completion.IsCompleted) Interlocked.CompareExchange(ref _token,token,null);
        throw new InvalidOperationException("无法写入剪贴板，请重试。");
    }

    internal async Task Confirm(Stream pipe,CancellationToken token)
    {
        var ready=await StudioLink.Receive<HttpReady>(pipe,token);
        if (ready.Proof!=_proof) throw new InvalidDataException();
        if (ready.Port==0)
        {
            Error=ListenError;
            throw new IOException();
        }
        if (!StudioLink.ValidPort(ready.Port) || _requested!=0 && ready.Port!=_requested) throw new InvalidDataException();
        _port=ready.Port;
        _ready.TrySetResult();
    }

    private string ListenError => Development
        ? $"无法监听 127.0.0.1:{_requested}。请检查端口占用，停止其他监听后重试。"
        : "本机 HTTP 无法监听。请重新选择权限，并更换端口或使用 stdio。";

    private async Task Watch(Process child,HttpBootstrap bootstrap,CancellationTokenSource stop)
    {
        using (child)
        {
            try
            {
                await StudioLink.Send(child.StandardInput.BaseStream,bootstrap,stop.Token);
                var exit=child.WaitForExitAsync();
                await Task.WhenAny(exit,_ready.Task).WaitAsync(TimeSpan.FromSeconds(15),stop.Token);
                await exit.WaitAsync(stop.Token);
                if (!stop.IsCancellationRequested) Error??=child.ExitCode==4 ? ListenError :
                    "HTTP 适配器已退出，请检查 ASP.NET Core 10 运行时并重新共享。";
            }
            catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or InvalidOperationException)
            {
                if (!stop.IsCancellationRequested) Error??="HTTP 适配器启动失败，请检查运行时和端口。";
            }
            finally
            {
                Interlocked.Exchange(ref _token,null);
                stop.Cancel();
                // Closing stdin also covers Studio crashes. Revoke immediately on an
                // explicit stop, without waiting for HTTP keep-alive or pending calls.
                try { if (!child.HasExited) child.Kill(); }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
                child.StandardInput.Close();
                await child.WaitForExitAsync();
            }
        }
    }
}
