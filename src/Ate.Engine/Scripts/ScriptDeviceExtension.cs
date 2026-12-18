using System.Text.Json;
using SimpleSharp.TestEngine;

namespace Ate.Scripts;

/// <summary>由宿主明确选中的仿真驱动。脚本只接收方法名和按契约投影的数据。</summary>
public sealed class ScriptDeviceExtension : ITestEngineExtension
{
    private sealed record Declaration(string Interface, int Version, string[] Methods);
    private readonly ScriptProject _project;
    private readonly TestContractId _contract;
    private readonly string[] _methods;
    private readonly string _model;
    public TestExtensionId Identity { get; }
    public string ProviderId => Identity.Id;

    public ScriptDeviceExtension(PluginLock plugins, string pluginId, TestContractId approvedInterface)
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
        Identity = new("script." + pluginId, 1);
        _model = $"{pluginId}@{plugin.Version}/{installed.Package.Checksum}";
        _contract = approvedInterface;
        _methods = declaration.Methods;
        var driver = $$"""
            const device = require({{JsonSerializer.Serialize("plugin:" + pluginId)}});
            const methods = {{JsonSerializer.Serialize(_methods.Append("verifySafeState"))}};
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
            contract => new Provider(contract, _project, _model));

    private sealed class Provider(TestDeviceInterface contract, ScriptProject project, string model) : ITestDeviceProvider
    {
        public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken cancellationToken)
        {
            foreach (var method in contract.Methods)
                foreach (var port in method.Inputs.Concat(method.Outputs)) CheckPort(port);
            if (definition.Configuration.Count != 0)
                throw new InvalidDataException("仿真接口驱动不接受额外设备配置。");
            return Task.FromResult<ITestDeviceSession>(new Session(definition.Id, model, contract,
                ScriptWorker.OpenDevice(project, cancellationToken)));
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

    private sealed class Session(string deviceId, string model, TestDeviceInterface contract, ScriptWorker worker) : ITestDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new("sim-" + deviceId, model,
            contract.Methods.Select(m => m.Name).ToHashSet(StringComparer.Ordinal), Simulation: true);
        private readonly SemaphoreSlim _gate = new(1, 1);

        private async Task<string> Invoke(string method, string payload, CancellationToken token)
        {
            if (payload.Length > 262144) throw new TestStepException("ScriptInputSize", "设备输入过大。", provenUnsent: true);
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => worker.Ask(new("invoke", Method: method, Payload: payload), token).Payload
                    ?? throw new InvalidDataException("设备未返回数据。"), token).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        public async Task<bool> VerifySafeStateAsync(CancellationToken cancellationToken) =>
            await Invoke("verifySafeState", "{}", cancellationToken).ConfigureAwait(false) == "true";

        public async Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken cancellationToken)
        {
            var method = contract.Methods.Single(m => m.Name == operation);
            var payload = JsonSerializer.Serialize(inputs.ToDictionary(p => p.Key, p => ToJson(p.Value)));
            var result = await Invoke(operation, payload, cancellationToken).ConfigureAwait(false);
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
