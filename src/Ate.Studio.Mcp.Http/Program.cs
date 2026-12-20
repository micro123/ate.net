using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ate.Collaboration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;

// A companion of exactly one Studio share. Never accept a URL, port or secret
// from command arguments, appsettings, ASPNETCORE_URLS or a network request.
if (args.Length != 0 || !Console.IsInputRedirected) return 2;
const int MaxBody = 512 << 10;
using var parent = Console.OpenStandardInput();
using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(10));
try
{
    var grant = await StudioLink.Receive<HttpBootstrap>(parent,lifetime.Token);
    if (grant.Instance == Guid.Empty || grant.Proof == Guid.Empty || !StudioLink.ValidPort(grant.Port)) return 2;
    if (grant.Development)
    {
        if (grant.Port!=StudioLink.DefaultHttpPort || grant.TokenHash!=null || grant.Expiry!=null) return 2;
        lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
    }
    else
    {
        if (grant.TokenHash is not {Length:32} || grant.Expiry is not { } expiry) return 2;
        var remaining = expiry - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromMinutes(15)) return 2;
        lifetime.CancelAfter(remaining);
    }
    // Even with no HTTP traffic, an unexpected parent exit closes the listener.
    _ = Task.Run(WatchParent);
    using var pipe = new NamedPipeClientStream(".",StudioLink.PipeName(grant.Instance),PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    await pipe.ConnectAsync(5000,lifetime.Token);
    var tools = new StudioTools(pipe,lifetime,waitForApproval:!grant.Development);
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { ContentRootPath=AppContext.BaseDirectory });
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrelCore().ConfigureKestrel(k =>
    {
        k.AddServerHeader=false;
        k.Limits.MaxRequestBodySize=MaxBody;
        k.Limits.MaxRequestHeadersTotalSize=16 << 10;
        k.Limits.MaxConcurrentConnections=32;
        k.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(10);
        k.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(30);
        k.Listen(IPAddress.Loopback,grant.Port,endpoint => endpoint.Protocols=HttpProtocols.Http1);
    });
    builder.Services.AddRouting();
    builder.Services.AddMcpServer(tools.Configure).WithHttpTransport(o =>
        o.SessionMode=HttpServerSessionMode.Stateless);
    await using var app = builder.Build();
    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    app.Use(async (context,next) =>
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers.CacheControl="no-store";
        int port=context.Connection.LocalPort;
        var origin=StudioLink.HttpOrigin(port);
        if (request.Host.Value != $"127.0.0.1:{port}" ||
            request.Headers.TryGetValue("Origin",out var origins) && (origins.Count!=1 || origins[0]!=origin))
        { response.StatusCode=403; return; }
        if (request.Path.Value!="/mcp" || request.QueryString.HasValue)
        { response.StatusCode=404; return; }
        if (!HttpMethods.IsPost(request.Method))
        { response.StatusCode=405; response.Headers.Allow="POST"; return; }
        if (!grant.Development && !Authorized(request,grant))
        { response.StatusCode=401; response.Headers.WWWAuthenticate="Bearer"; return; }
        if (!request.HasJsonContentType()) { response.StatusCode=415; return; }
        if (request.ContentLength is > MaxBody)
        {
            // Kestrel cannot drain an over-limit body for reuse on HTTP/1.1.
            response.Headers.Connection="close";
            response.StatusCode=413;
            return;
        }

        await ready.Task.WaitAsync(lifetime.Token);
        using var abort = lifetime.Token.Register(context.Abort);
        if (!await ValidVersion(context)) return;
        await next(context);
    });
    app.MapMcp("/mcp");

    try { await app.StartAsync(lifetime.Token); }
    catch (IOException)
    {
        await StudioLink.Send(pipe,new HttpReady(grant.Proof,0),lifetime.Token);
        return 4;
    }
    int port=new Uri(app.Urls.Single()).Port;
    await StudioLink.Send(pipe,new HttpReady(grant.Proof,port),lifetime.Token);
    ready.SetResult();
    await app.WaitForShutdownAsync(lifetime.Token);
    return 0;
}
catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or
    JsonException or InvalidDataException or OperationCanceledException or InvalidOperationException)
{
    // Do not emit exception details, headers, argument values or pipe frames.
    return 3;
}

async Task WatchParent()
{
    try { await parent.ReadExactlyAsync(new byte[1]); }
    catch (IOException) { }
    try { lifetime.Cancel(); }
    catch (ObjectDisposedException) { }
}

static bool Authorized(HttpRequest request,HttpBootstrap grant)
{
    var values=request.Headers.Authorization;
    if (DateTimeOffset.UtcNow>=grant.Expiry || values.Count!=1 || values[0] is not { Length:71 } value ||
        !value.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase)) return false;
    return CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.ASCII.GetBytes(value[7..])),grant.TokenHash);
}

// The SDK uses the header to choose its legacy or modern pipeline. A modern
// body must not fall back to the old pipeline when the version header is lost.
// Let the SDK perform method/name/encoding checks and protocol negotiation.
static async Task<bool> ValidVersion(HttpContext context)
{
    var request=context.Request;
    var versions=request.Headers["MCP-Protocol-Version"];
    if (versions.Count==1 && versions[0]=="2026-07-28") return true;
    request.EnableBuffering(bufferThreshold:MaxBody,bufferLimit:MaxBody);
    try
    {
        using var doc=await JsonDocument.ParseAsync(request.Body,new JsonDocumentOptions
            { AllowDuplicateProperties=false },context.RequestAborted);
        request.Body.Position=0;
        var root=doc.RootElement;
        if (root.ValueKind!=JsonValueKind.Object) return true;
        var method=root.TryGetProperty("method",out var field) && field.ValueKind==JsonValueKind.String ? field.GetString():null;
        bool mismatch=root.TryGetProperty("params",out var args) && args.ValueKind==JsonValueKind.Object &&
            args.TryGetProperty("_meta",out var meta) && meta.ValueKind==JsonValueKind.Object &&
            meta.TryGetProperty("io.modelcontextprotocol/protocolVersion",out var version) &&
            (version.ValueKind!=JsonValueKind.String || version.GetString()!=versions.ToString());
        bool legacyDiscovery=method=="server/discover" && versions.Count==1 &&
            versions[0] is "2025-11-25" or "2025-06-18" or "2025-03-26";
        if (!mismatch && !legacyDiscovery && (versions.Count==1 || versions.Count==0 && method=="initialize"))
            return true;
        object? id=root.TryGetProperty("id",out var identifier) && identifier.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? identifier:null;
        context.Response.StatusCode=400;
        await context.Response.WriteAsJsonAsync(new {jsonrpc="2.0",id,
            error=new {code=-32020,message="Missing or mismatched MCP-Protocol-Version header"}},context.RequestAborted);
        return false;
    }
    catch (JsonException)
    {
        context.Response.StatusCode=400;
        await context.Response.WriteAsJsonAsync(new {jsonrpc="2.0",id=(string?)null,
            error=new {code=-32700,message="Invalid JSON"}},context.RequestAborted);
        return false;
    }
}
