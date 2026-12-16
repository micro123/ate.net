using System.Runtime.Loader;
using SimpleSharp.TestEngine;

namespace Ate.Components;

// One collectible context per approved image and batch. One factory, converter and step per invocation.
// This is an in-process trust boundary, not a sandbox for untrusted code.
internal sealed class ExtensionExecution(Dictionary<string,ExtensionStore.Installed> approved) : IDisposable
{
    private sealed class Module(ExtensionStore.Installed installed) : AssemblyLoadContext(isCollectible:true)
    {
        private Type? _entry;

        internal IAteExtension Create()
        {
            Type type;
            lock (this)
            {
                if (_entry == null)
                {
                    using var stream = new MemoryStream(installed.Image,false);
                    var entries = LoadFromStream(stream).GetExportedTypes().Where(t => !t.IsAbstract &&
                        typeof(IAteExtension).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null).ToArray();
                    if (entries.Length != 1) throw new InvalidDataException("扩展必须有且仅有一个公开注册入口");
                    _entry = entries[0];
                }
                type = _entry;
            }
            var extension = (IAteExtension)Activator.CreateInstance(type)!;
            if (!Matches(extension.Declaration,installed.Contract))
                throw new InvalidDataException("程序集公开接口与独立登记清单不一致");
            return extension;
        }
    }

    private readonly Dictionary<string,Module> _modules = [];
    private static bool Matches<T>(T left,T right) =>
        LibraryFile.Encode(left).AsSpan().SequenceEqual(LibraryFile.Encode(right));

    private Module Get(string id)
    {
        lock (_modules)
        {
            if (!_modules.TryGetValue(id,out var module)) _modules[id] = module = new(approved[id]);
            return module;
        }
    }

    public void Dispose()
    {
        lock (_modules)
        {
            foreach (var module in _modules.Values) module.Unload();
            _modules.Clear();
        }
    }

    private sealed class Inputs(IReadOnlyDictionary<string,ExtensionSignal> signals,
        IReadOnlyDictionary<string,TestValue> tables,InspectionInput? inspection) : IExtensionInputs
    {
        public InspectionInput? Inspection => inspection;
        public TestValue Table(string input) => tables.TryGetValue(input,out var rows)
            ? rows : throw new InvalidDataException($"未连接记录表 {input}");
        public ExtensionSignal Signal(string input) => signals.TryGetValue(input,out var signal)
            ? signal : throw new InvalidDataException($"未连接通道 {input}");
    }

    internal async Task<ComponentResult> Execute(ComponentDefinition node,TestStepContext context,
        IReadOnlyDictionary<string,ExtensionSignal> signals,IReadOnlyDictionary<string,TestValue> tables,
        InspectionInput? inspection,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var call = node.Managed!;
        var extension = Get(call.Module.Id).Create();
        var algorithm = approved[call.Module.Id].Resolve(call);
        var registration = extension.Register(algorithm,new Inputs(signals,tables,inspection));
        var expected = algorithm.Register(registration.Create);
        if (registration.TypeId != expected.TypeId || registration.Version != expected.Version ||
            !Matches(registration.Inputs,expected.Inputs) || !Matches(registration.Outputs,expected.Outputs) ||
            registration.Resources is { Count:>0 } || registration.RequiredDeviceCapabilities is { Count:>0 } ||
            registration.RetrySafety != TestRetrySafety.Never || registration.SupportsRetest || registration.DebugSelection != null)
            throw new InvalidDataException($"{call} 不允许变更算法端口或请求设备资源");
        var step = registration.Create() ?? throw new InvalidDataException($"{call} 未创建算法实例");
        token.ThrowIfCancellationRequested();
        var output = await step.ExecuteAsync(context,token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (output?.Values == null || output.Values.Count != algorithm.Outputs.Length ||
            !Enum.IsDefined(output.Verdict) || output.Diagnostics?.Count > 128)
            throw new InvalidDataException($"{call} 输出或诊断规模无效");
        var values = new Dictionary<string,TestValue>();
        foreach (var port in algorithm.Outputs)
        {
            if (!output.Values.TryGetValue(port.Key,out var value) || value == null)
                throw new InvalidDataException($"{call} 缺少输出 {port.Key}");
            var target = node.Outputs.Single(p => p.From == port.Key);
            if (port.Native != null)
            {
                port.Native.Validate(value);
                var converter = extension.Converter(port.Type.Identity);
                if (converter == null || !ComponentRules.SameType(converter.Type,port.Type))
                    throw new InvalidDataException($"{call} 缺少匹配的类型转换 {port.Type.Identity}");
                var mapped = converter.ToPublic(value,token);
                target.Type.Project(mapped);
                converter.Validate(mapped);
                if (!value.Equals(converter.FromPublic(mapped,token)))
                    throw new InvalidDataException($"{call} 类型转换无法无损还原 {port.Type.Identity}");
                value = mapped;
            }
            target.Type.Project(value);
            values.Add(target.Key,value);
        }
        token.ThrowIfCancellationRequested();
        return new(values,output.Verdict)
        {
            Diagnostics=(output.Diagnostics ?? []).Select(m => !string.IsNullOrWhiteSpace(m) && m.Length <= 1024
                ? m : throw new InvalidDataException("扩展诊断为空或过长")).ToArray()
        };
    }
}
