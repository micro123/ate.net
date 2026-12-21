using System.Text.Json;
using SimpleSharp.TestEngine;

namespace Ate.Scripts;

/// <summary>由宿主明确选中的驱动。服务访问需要与完整插件锁匹配的独立授权。</summary>
public sealed class ScriptDeviceExtension : ITestEngineExtension
{
    private sealed record Declaration(string Interface, int Version, string[] Methods, TestServiceRequirement[]? Requires = null);
    private readonly ScriptServiceGrant? _grant;
    private readonly IReadOnlyDictionary<string, ScriptServiceGrant>? _devices;

    /// <summary>Bind one locked driver to multiple explicit device profiles without exposing endpoint selection to JS.</summary>
    public static ScriptDeviceExtension BindDevices(PluginLock plugins, string pluginId, TestContractId approvedInterface,
        IReadOnlyDictionary<string, ScriptServiceGrant> grants) => new(plugins, pluginId, approvedInterface, grants);

    private ScriptDeviceExtension(PluginLock plugins, string pluginId, TestContractId approvedInterface,
        IReadOnlyDictionary<string, ScriptServiceGrant> grants)
        : this(plugins, pluginId, approvedInterface, grants.Values.First())
    {
        _devices = grants.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        foreach (var grant in _devices.Values)
            if (grant.PluginId != pluginId || !plugins.Equals(grant.ApprovedLock) ||
                !grant.Plan.Requires.OrderBy(r => r.Alias, StringComparer.Ordinal).SequenceEqual(
                    _grant!.Plan.Requires.OrderBy(r => r.Alias, StringComparer.Ordinal)))
                throw new InvalidDataException("设备授权与驱动不匹配。");
    }
    private readonly ScriptProject _project;
    private readonly TestContractId _contract;
    private readonly string[] _methods;
    private readonly string _model;
    public TestExtensionId Identity { get; }
    public string ProviderId => Identity.Id;

    public ScriptDeviceExtension(PluginLock plugins, string pluginId, TestContractId approvedInterface, ScriptServiceGrant? grant = null)
    {
        var installed = plugins.Get(pluginId);
        if (!installed.Grant.Split(',').Contains("driver")) throw new InvalidDataException("插件未获得 driver 授权。");
        var plugin = installed.Plugin;
        var index = plugin.Files.IndexOf("device-interface.json");
        if (index < 0) throw new InvalidDataException("插件缺少 device-interface.json。");
        var declaration = JsonSerializer.Deserialize<Declaration>(plugin.Files[index].Text, RunPackage.Strict);
        if (declaration?.Methods is not { Length: > 0 and <= 256 } ||
            new TestContractId(declaration.Interface, declaration.Version) != approvedInterface ||
            declaration.Methods.Any(name => string.IsNullOrWhiteSpace(name) || name == "verifySafeState"))
            throw new InvalidDataException("仿真驱动接口与宿主选择不匹配。");
        var requirements = declaration.Requires ?? [];
        if (grant == null ? requirements.Length != 0 :
            !plugins.Equals(grant.ApprovedLock) || grant.PluginId != pluginId || requirements.Length == 0 ||
            !requirements.OrderBy(r => r.Alias, StringComparer.Ordinal).SequenceEqual(
                grant.Plan.Requires.OrderBy(r => r.Alias, StringComparer.Ordinal)))
            throw new InvalidDataException("通信授权与插件锁、入口或服务声明不匹配。");
        _grant = grant;
        Identity = new("script." + pluginId, 1);
        _model = $"{pluginId}@{plugin.Version}/{installed.Package.Checksum}";
        _contract = approvedInterface;
        _methods = declaration.Methods;
        var driver = $$"""
            const device = require({{JsonSerializer.Serialize("plugin:" + pluginId)}});
            const methods = {{JsonSerializer.Serialize(grant == null ? _methods.Append("verifySafeState") : _methods)}};
            for (const name of methods) {
                if (!Object.hasOwn(device, name) || typeof device[name] !== "function")
                    throw new Error("Missing driver method: " + name);
            }
            function invokeDevice(name, payload) {
                if (!methods.includes(name)) throw new Error("Unknown driver method");
                const result = device[name](JSON.parse(payload));
                if (result && typeof result.then === "function") throw new Error("Expected synchronous device method");
                return JSON.stringify(result, (key, value) => {
                    if (typeof value === "number" && !Number.isFinite(value)) throw new Error("Non-finite number");
                    if (["undefined","function","symbol"].includes(typeof value)) throw new Error("Invalid device value");
                    return value;
                });
            }
            """;
        _project = new(driver, "", "", Plugins: plugins);
        _ = new ModuleGraph(_project);
    }

    public void Register(TestExtensionBuilder builder) =>
        builder.ImplementDeviceInterface(ProviderId, 1, _contract, _methods,
            CreateProvider);

    internal ITestDeviceProvider CreateProvider(TestDeviceInterface contract)
    {
        if (contract.Identity != _contract ||
            !_methods.Order(StringComparer.Ordinal).SequenceEqual(contract.Methods.Select(m => m.Name).Order(StringComparer.Ordinal)))
            throw new InvalidDataException("驱动方法集与设备接口不匹配。");
        return new Provider(contract, _project, _model, _grant, _devices);
    }

    private sealed class Provider(TestDeviceInterface contract, ScriptProject project, string model,
        ScriptServiceGrant? defaultGrant, IReadOnlyDictionary<string, ScriptServiceGrant>? devices) : ITestDeviceProvider
    {
        public async Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken cancellationToken)
        {
            foreach (var method in contract.Methods)
                foreach (var port in method.Inputs.Concat(method.Outputs)) CheckPort(port);
            if (definition.Configuration.Count != 0)
                throw new InvalidDataException("仿真接口驱动不接受额外设备配置。");
            var grant = devices == null ? defaultGrant : devices.TryGetValue(definition.Id, out var selected) ? selected :
                throw new InvalidDataException("设备没有已批准的通信绑定。");
            if (grant == null) return new Session(definition.Id, model, contract, ScriptWorker.OpenDevice(project, cancellationToken));
            var scope = await grant.Plan.OpenAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var policy = grant.CreatePolicy(scope);
                if (!grant.Plan.Requires.Select(r => r.Alias).Order(StringComparer.Ordinal).SequenceEqual(policy.Methods.Keys.Order(StringComparer.Ordinal)))
                    throw new InvalidDataException("服务门面与授权不匹配。");
                var identity = await policy.IdentifyAsync(cancellationToken).ConfigureAwait(false);
                ScriptWorker worker;
                try { worker = ScriptWorker.OpenDevice(project, cancellationToken, policy.Methods, grant.Debug); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // Top-level plugin code can include arbitrary text in its exception. Only the local
                    // diagnostic sink may inspect it. Do not forward that message as an inner error.
                    grant.Diagnostic?.Invoke(error);
                    throw new InvalidDataException("设备驱动初始化未完成，请在驱动工作区核对脚本。");
                }
                return new ServiceSession(new Session(definition.Id, model, contract, worker), scope, policy,
                    identity with { Model = identity.Model + "/" + model }, grant.Diagnostic,
                    token => new Session(definition.Id, model, contract, ScriptWorker.OpenDevice(project, token, policy.Methods, grant.Debug)));
            }
            catch (Exception opening)
            {
                try { await scope.DisposeAsync().ConfigureAwait(false); }
                catch (Exception close) { throw new AggregateException(opening, close); }
                throw;
            }
        }

        private static void CheckPort(TestParameter port)
        {
            if (port.Sensitive || port.Kind == TestValueKind.Artifact ||
                port.Kind == TestValueKind.Record && port.Members == null ||
                port.Kind == TestValueKind.Array && port.Element == null)
                throw new InvalidDataException("脚本设备仅支持公开且形状明确的数据端口。");
            if (port.Element != null) CheckPort(port.Element);
            foreach (var field in port.Members ?? []) CheckPort(field);
        }
    }

    private sealed class ServiceSession(Session initial, TestServiceScope scope, IScriptDevicePolicy policy,
        TestDeviceIdentity identity, Action<Exception>? diagnostic, Func<CancellationToken, Session> reopen) : ITestScopedDeviceSession
    {
        private Session? _driver = initial;
        private long _generation = (policy as IScriptSessionGeneration)?.Generation ?? 0;
        public TestDeviceIdentity Identity => identity;
        private bool _failed;
        private readonly SemaphoreSlim _gate = new(1, 1);
        public async Task<bool> VerifySafeStateAsync(CancellationToken token) =>
            await policy.VerifySafeStateAsync(token).ConfigureAwait(false) && !_failed;

        public async Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(TestDeviceOperation context, string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                context.CheckDispatch();
                if (context.Cleanup) return await policy.CleanupAsync(context, operation, inputs, token).ConfigureAwait(false);
                if (_failed) throw new TestStepException("ScriptRetired", "设备脚本已退场。", stateKnown: false);
                if (policy is IScriptSessionGeneration current && current.Generation != _generation)
                {
                    var previous = _driver!;
                    _driver = null;
                    await previous.DisposeAsync().ConfigureAwait(false);
                    _driver = reopen(token);
                    _generation = current.Generation;
                }
                var result = await _driver!.CallAsync(operation, inputs, token, new(context, policy)).ConfigureAwait(false);
                policy.VerifyResult(context, result);
                return result;
            }
            catch (Exception error)
            {
                _failed = true;
                diagnostic?.Invoke(error);
                throw new TestStepException("ScriptServiceFailed", "设备方法未确认完成。", stateKnown: false, inner: error);
            }
            finally { _gate.Release(); }
        }

        public async ValueTask DisposeAsync()
        {
            _gate.Dispose();
            try { if (_driver != null) await _driver.DisposeAsync().ConfigureAwait(false); }
            finally { await scope.DisposeAsync().ConfigureAwait(false); }
        }
    }

    private sealed class Session(string deviceId, string model, TestDeviceInterface contract, ScriptWorker worker) : ITestDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new("sim-" + deviceId, model,
            contract.Methods.Select(m => m.Name).ToHashSet(StringComparer.Ordinal), Simulation: true);
        private readonly SemaphoreSlim _gate = new(1, 1);

        private async Task<string> Invoke(string method, string payload, CancellationToken token, ScriptServiceInvocation? invocation = null)
        {
            if (payload.Length > 262144) throw new TestStepException("ScriptInputSize", "设备输入过大。", provenUnsent: true);
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => worker.Ask(new("invoke", Method: method, Payload: payload,
                    Operation: invocation?.Id ?? default), token, invocation).Payload
                    ?? throw new InvalidDataException("设备未返回数据。"), token).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        public async Task<bool> VerifySafeStateAsync(CancellationToken cancellationToken) =>
            await Invoke("verifySafeState", "{}", cancellationToken).ConfigureAwait(false) == "true";

        public Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken cancellationToken) =>
            CallAsync(operation, inputs, cancellationToken, null);

        internal async Task<IReadOnlyDictionary<string, TestValue>> CallAsync(string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken cancellationToken, ScriptServiceInvocation? invocation)
        {
            var method = contract.Methods.Single(m => m.Name == operation);
            var payload = JsonSerializer.Serialize(inputs.ToDictionary(p => p.Key, p => ToJson(p.Value)));
            var result = await Invoke(operation, payload, cancellationToken, invocation).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(result, new() { AllowDuplicateProperties = false, MaxDepth = 20 });
            return Record(doc.RootElement, method.Outputs);
        }

        private static object? ToJson(TestValue value) => value.Kind switch
        {
            TestValueKind.Number => value.Number, TestValueKind.Boolean => value.Boolean,
            TestValueKind.Text => value.Text, TestValueKind.Null => null,
            TestValueKind.Array => value.Items.Select(ToJson).ToArray(),
            TestValueKind.Record => value.Fields.ToDictionary(p => p.Key, p => ToJson(p.Value)),
            _ => throw new InvalidDataException("不支持的脚本设备输入。")
        };

        private static Dictionary<string, TestValue> Record(JsonElement element, IReadOnlyList<TestParameter> ports) =>
            element.EnumerateObject().ToDictionary(p => p.Name, p => FromJson(p.Value,
                ports.SingleOrDefault(port => port.Name == p.Name) ?? throw new InvalidDataException("设备返回未声明的字段。")));

        private static TestValue FromJson(JsonElement element, TestParameter port) =>
            element.ValueKind == JsonValueKind.Null ? TestValue.Null : port.Kind switch
            {
                TestValueKind.Number => TestValue.Numeric(element.GetDouble(), port.Unit),
                TestValueKind.Boolean => TestValue.Bool(element.GetBoolean()),
                TestValueKind.Text => TestValue.String(element.GetString()!),
                TestValueKind.Array => TestValue.List(element.EnumerateArray().Select(item => FromJson(item, port.Element!))),
                TestValueKind.Record => TestValue.Record(Record(element, port.Members!)),
                _ => throw new InvalidDataException("不支持的脚本设备输出。")
            };

        public ValueTask DisposeAsync()
        {
            worker.Dispose();
            _gate.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
