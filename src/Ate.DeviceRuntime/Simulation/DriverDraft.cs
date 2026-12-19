using System.Text;
using System.Text.Json;
using Acornima.Ast;
using Ate.Devices;
using Ate.Extensions;
using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate.Simulation;

/// <summary>Editable simulator settings. No authorization, debugger state or raw trace is persisted.</summary>
internal sealed record DriverDraft(int Version, string Id, string Release, TestContractId Interface,
    SimulationLink Link, string Source, string Method, double Input)
{
    internal DeviceDomain Domain => DeviceHost.Current.Describe(Interface);
    internal DevicePrimitive Primitive => Domain.Primitives.SingleOrDefault(p => p.Method.Name == Method)
        ?? throw new InvalidDataException("请选择一个接口方法。");
    internal string Entry => SimulationRuntime.Template(Domain) + ".js";
    internal string DebugFile => $"plugin:{Id}/{Entry}";

    internal static string ServiceHelp(DeviceDomain domain) =>
        domain.Service == TemperatureProbe.Requirement ? "transport.exchange(bytes, length)\n仅读取模拟温度寄存器，返回 7 字节。" :
        domain == SimulationRuntime.Meter ? "scpi.queryNumber(text)\n仅读取直流电压、直流电流。" :
        "scpi.command(text)\nscpi.queryNumber(text)" +
            (domain == SimulationRuntime.Source ? "\nscpi.query(text)" : "") +
            "\n写入值须与方法参数一致。";

    internal static DriverDraft New(DeviceDomain domain)
    {
        var template = SimulationRuntime.Template(domain);
        var first = domain.Primitives[0];
        return new(2, "lab-" + template, "1.0.0", domain.Contract.Identity, new(domain.Transports[0]),
            BuiltInDriver.Read(template).ReplaceLineEndings("\n"), first.Method.Name, first.Default);
    }

    private void Validate()
    {
        if (Version != 2 || Interface == null || Link == null || Source == null || Encoding.UTF8.GetByteCount(Source) > 65536)
            throw new InvalidDataException("需要第 2 版驱动草稿，脚本最大为 64 KiB。");
        if (!PluginManifest.ValidId(Id) || !PluginManifest.ValidVersion(Release))
            throw new InvalidDataException("驱动标识需小写字母开头，允许数字和短横线，最多 32 字符。版本请填写如 1.0.0。");
        Domain.Check(Link);
        Primitive.CheckValue(Input);
        if (Primitive.Input == null && Input != 0) throw new InvalidDataException("所选方法不接受输入。");
    }

    internal void Save(string path)
    {
        Validate();
        if (!path.EndsWith(".atebench", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("草稿需要 .atebench 扩展名。");
        DeviceExtensionStore.Write(path, JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions { WriteIndented = true }), overwrite:false);
    }

    internal static DriverDraft Open(byte[] bytes)
    {
        if (bytes.Length > 512 * 1024) throw new InvalidDataException("驱动草稿过大。");
        using var doc = JsonDocument.Parse(bytes);
        if (doc.RootElement.TryGetProperty("Version", out var version) && version.GetInt32() == 1)
        {
            var old = BenchSettings.Open(bytes);
            if (old.Driver != "JavaScript") throw new InvalidDataException("请在设备与通信中打开 C# 电源配置。");
            return New(SimulationRuntime.Source) with { Source = old.Source, Input = old.Voltage,
                Link = new(old.Transport, old.TimeoutMs, old.Baud, old.Terminator) };
        }
        var draft = JsonSerializer.Deserialize<DriverDraft>(bytes, RunPackage.Strict)
            ?? throw new InvalidDataException("未读取到驱动草稿。");
        draft.Validate();
        return draft;
    }

    internal DeviceDriver Check()
    {
        Validate();
        var driver = SimulationRuntime.Driver(Domain, "JavaScript", Source, Id, Release);
        DeviceModules.CheckScript(driver);
        DeviceExtensionStore.Local.Read().CheckModules(driver);
        // The workbench template exports a literal table. Inspect it without running top-level code.
        // Worker startup and each device call still validate the actual exports and typed values.
        var program = new Acornima.Parser().ParseScript(driver.Source, Entry, strict: true);
        var exports = program.Body.OfType<ExpressionStatement>().Select(s => s.Expression)
            .OfType<AssignmentExpression>().Where(a => a.Left is MemberExpression
                { Object: Identifier { Name: "module" }, Property: Identifier { Name: "exports" }, Computed:false }).ToArray();
        if (exports.Length != 1 || exports[0].Right is not ObjectExpression table)
            throw new InvalidDataException("请按模板使用一次 module.exports = { … } 导出同步方法。");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in table.Properties)
        {
            if (item is not Property { Computed:false, Key: Identifier key } property ||
                property.Value is not (FunctionExpression { Async:false, Generator:false } or ArrowFunctionExpression { Async:false }) ||
                !names.Add(key.Name) || !Domain.Contract.Methods.Any(m => m.Name == key.Name))
                throw new InvalidDataException($"第 {item.Location.Start.Line} 行需要接口声明的同步方法，不可重复。");
        }
        var missing = Domain.Contract.Methods.Where(m => !names.Contains(m.Name)).Select(m => m.Name).ToArray();
        if (missing.Length != 0) throw new InvalidDataException("缺少方法 " + string.Join("、", missing));
        var plugins = BuiltInDriver.Create(SimulationRuntime.Template(Domain), driver.Source, Domain.Contract, Domain.Service!, Id, Release);
        _ = new ModuleGraph(new("", "", "", Plugins:plugins));
        return driver;
    }

    internal static string Signature(TestDeviceMethod method)
    {
        static string Parameter(TestParameter p) => p.Name + " " +
            (p.Members != null ? "{ " + string.Join(", ", p.Members.Select(Parameter)) + " }" :
            p.Kind == TestValueKind.Number ? (string.IsNullOrEmpty(p.Unit) ? "Number" : p.Unit) : p.Kind.ToString());
        return method.Name + "(" + string.Join(", ", method.Inputs.Select(Parameter)) + ") → " +
            (method.Outputs.Count == 0 ? "{}" : string.Join(", ", method.Outputs.Select(Parameter)));
    }
}
