using System.Text.Json;
using SimpleSharp.TestEngine;

namespace Ate.Scripts;

/// <summary>Host-only grant. A manifest can request a capability but cannot supply its own grant.</summary>
public sealed record ScriptServiceGrant(PluginLock ApprovedLock, string PluginId, TestServicePlan Plan,
    Func<ITestServiceResolver, IScriptDevicePolicy> CreatePolicy)
{
    // Set by the local driver workbench only. Neither a project nor a package carries debug rights.
    internal DebugPoint? Debug { get; init; }
    internal Action<Exception>? Diagnostic { get; init; }
}

/// <summary>Host controls identity, method allowlist, wire calls and independent recovery.</summary>
public interface IScriptDevicePolicy
{
    IReadOnlyDictionary<string, string[]> Methods { get; }
    Task<TestDeviceIdentity> IdentifyAsync(CancellationToken token);
    Task<bool> VerifySafeStateAsync(CancellationToken token);
    Task<JsonElement> InvokeAsync(TestDeviceOperation operation, int sequence, string alias, string method,
        JsonElement arguments, CancellationToken token);
    void VerifyResult(TestDeviceOperation operation, IReadOnlyDictionary<string, TestValue> result);
    Task<IReadOnlyDictionary<string, TestValue>> CleanupAsync(TestDeviceOperation context, string operation,
        IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token);
}

internal interface IScriptSessionGeneration
{
    long Generation { get; }
}

internal sealed record ServiceCall(Guid Id, int Sequence, string Alias, string Method, string Arguments);
internal sealed record ServiceResult(Guid Id, int Sequence, JsonElement Value);

internal sealed class ScriptServiceInvocation(TestDeviceOperation operation, IScriptDevicePolicy policy)
{
    private int _sequence;
    private int _bytes;
    internal Guid Id => operation.Id;
    internal async Task<ServiceResult> DispatchAsync(ServiceCall request, CancellationToken token)
    {
        if (request.Id != Id || request.Sequence != ++_sequence || _sequence > 32 ||
            request.Arguments is not { Length: <= 32768 } || !policy.Methods.TryGetValue(request.Alias, out var methods) ||
            !methods.Contains(request.Method, StringComparer.Ordinal))
            throw new InvalidDataException("未授权或乱序的脚本服务请求。");
        Charge(request.Arguments);
        using var arguments = JsonDocument.Parse(request.Arguments, new() { MaxDepth = 8, AllowDuplicateProperties = false });
        if (arguments.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("服务参数必须是数组。");
        token.ThrowIfCancellationRequested();
        operation.CheckDispatch();
        var result = await policy.InvokeAsync(operation, _sequence, request.Alias, request.Method,
            arguments.RootElement, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Charge(result.GetRawText());
        return new(Id, _sequence, result);
    }
    private void Charge(string value)
    {
        if ((_bytes += System.Text.Encoding.UTF8.GetByteCount(value)) > 131072)
            throw new InvalidDataException("设备方法的通信数据超限。");
    }
}

/// <summary>Worker-side synchronous facade. No device object crosses the process boundary.</summary>
internal sealed class ScriptServiceClient(IReadOnlyDictionary<string, string[]> methods)
{
    private Guid _operation;
    private int _sequence;
    internal void Begin(Guid operation) => (_operation, _sequence) = (operation, 0);
    internal void Install(Jint.Engine engine)
    {
        engine.SetValue("__ateInvoke", new Func<string, string, string, string>(Invoke));
        engine.Execute($$"""
            ((send, services) => {
                for (const [name, methods] of Object.entries(services)) {
                    const api = Object.create(null);
                    for (const method of methods)
                        api[method] = (...args) => JSON.parse(send(name, method, JSON.stringify(args)));
                    Object.defineProperty(globalThis, name, {value: Object.freeze(api)});
                }
            })(__ateInvoke, {{JsonSerializer.Serialize(methods)}});
            """);
    }
    private string Invoke(string alias, string method, string args)
    {
        if (_operation == Guid.Empty || !methods.TryGetValue(alias, out var allowed) ||
            !allowed.Contains(method, StringComparer.Ordinal) || args.Length > 32768 || ++_sequence > 32)
            throw new InvalidDataException("无效的服务调用。");
        var request = new ServiceCall(_operation, _sequence, alias, method, args);
        Console.WriteLine(JsonSerializer.Serialize(new WorkerReply(Service: request, Operation: _operation)));
        var response = JsonSerializer.Deserialize<ServiceResult>(Console.ReadLine() ?? throw new EndOfStreamException());
        if (response == null || response.Id != _operation || response.Sequence != _sequence)
            throw new InvalidDataException("服务应答不匹配。");
        return response.Value.GetRawText();
    }
}
