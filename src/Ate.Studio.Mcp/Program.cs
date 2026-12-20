using System.IO.Pipes;
using Ate.Collaboration;
using ModelContextProtocol.Server;

bool waitForApproval=args is ["--instance",_,"--wait-for-approval"];
if ((!waitForApproval && args is not ["--instance",_]) || !Guid.TryParseExact(args[1],"N",out var instance)) return 2;
using var pipe = new NamedPipeClientStream(".",StudioLink.PipeName(instance),PipeDirection.InOut,
    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
try { await pipe.ConnectAsync(5000); }
catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return 3; }
using var lifetime = new CancellationTokenSource();
var options = new McpServerOptions();
new StudioTools(pipe,lifetime,waitForApproval).Configure(options);
await using var server = McpServer.Create(new StdioServerTransport(options),options);
try { await server.RunAsync(lifetime.Token); }
catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
return 0;
