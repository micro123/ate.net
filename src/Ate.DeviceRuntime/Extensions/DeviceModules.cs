using Acornima.Ast;
using Ate.Scripts;
using Ate.Devices;
using Ate.Simulation;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Extensions;

[Flags]
internal enum DeviceAudience { None = 0, Studio = 1, Runner = 2, Both = Studio | Runner }

internal sealed record DeviceModule(TestExtensionId Identity, string Title, TestExtensionId[] Requires,
    string[] Capabilities, bool Fixed = false);

/// <summary>Trusted module definitions are provided by the application. Files may select only known identities.</summary>
internal static class DeviceModules
{
    private static readonly TestExtensionId Host = new("ate.device-host", 1);
    private static readonly TestExtensionId Worker = new("ate.script-worker", 1);
    private static readonly TestExtensionId Channel = new("ate.communication", 1);
    private static readonly TestExtensionId Scpi = new("ate.scpi", 1);
    private static readonly TestExtensionId Line = new("ate.line-device", 1);

    internal static readonly DeviceModule[] All =
    [
        new(Host, "设备运行宿主", [], ["仿真设备会话", "设备票据", "资源预约与关断核验"], Fixed:true),
        new(Worker, "JavaScript 驱动", [Host], ["隔离脚本进程", "按方法授权"]),
        new(Channel, "模拟通信", [Host], ["回环 TCP", "虚拟 UART", "内存帧", CommunicationServices.Bytes.Id]),
        new(Scpi, "SCPI 仪器命令", [Channel], [CommunicationServices.Scpi.Id]),
        new(Line, "自定义行协议设备", [Host, Channel], ["声明式设备类型", "虚拟 UART 行交换"]),
        ..SimulationRuntime.Domains.GroupBy(d => d.Extension.Identity).Select(group =>
            new DeviceModule(group.Key, string.Join("、", group.Select(d => d.Title)), [Host],
                [..group.SelectMany(d => new[] { d.Contract.Identity.Id }.Concat(d.Primitives.Select(p => p.Title)))]))
    ];

    internal static TestExtensionId[] Dependencies(DeviceDriver driver)
    {
        var roots = new List<TestExtensionId> { driver.Definition == null ? driver.Extension : Line };
        if (driver.Language == "JavaScript") roots.Add(Worker);
        if (driver.Service != null)
            roots.Add(driver.Service.Contract == CommunicationServices.Scpi ? Scpi :
                driver.Service.Contract == CommunicationServices.Bytes ? Channel :
                throw new InvalidDataException("设备所需的通信服务未登记。"));
        return Resolve(roots, All);
    }

    internal static TestExtensionId[] Resolve(IEnumerable<TestExtensionId> roots, IReadOnlyList<DeviceModule> modules)
    {
        var seen = new HashSet<TestExtensionId>();
        var visiting = new HashSet<TestExtensionId>();
        var result = new List<TestExtensionId>();
        void Visit(TestExtensionId id)
        {
            if (seen.Contains(id)) return;
            if (!visiting.Add(id)) throw new InvalidDataException($"扩展 {id.Id} 存在循环依赖。");
            var matches = modules.Where(m => m.Identity.Id == id.Id).ToArray();
            if (matches.Length != 1 || matches[0].Identity.Version != id.Version)
                throw new InvalidDataException($"扩展 {id.Id} v{id.Version} 缺失、重复或不兼容。");
            foreach (var dependency in matches[0].Requires) Visit(dependency);
            visiting.Remove(id);
            seen.Add(id);
            result.Add(id);
        }
        foreach (var root in roots) Visit(root);
        return [..result];
    }

    internal static bool BuiltIn(DeviceDriver driver) =>
        driver.Definition == null && SimulationRuntime.Driver(driver.Domain, driver.Language) == driver;

    internal static void CheckScript(DeviceDriver driver)
    {
        driver.Validate();
        if (driver.Language != "JavaScript" ||
            SimulationRuntime.Domains.Any(d => d.Languages.Any(l => SimulationRuntime.Driver(d, l).Id == driver.Id)))
            throw new InvalidDataException("只能安装自定义 JavaScript 驱动，驱动标识不能与宿主内置驱动相同。");
        var domain = driver.Domain;
        var name = SimulationRuntime.Template(domain);
        // The workbench template exports a literal table. Inspect it without running top-level code.
        // Worker startup and each device call still validate the actual exports and typed values.
        var program = new Acornima.Parser().ParseScript(driver.Source, name + ".js", strict: true);
        var exports = program.Body.OfType<ExpressionStatement>().Select(s => s.Expression)
            .OfType<AssignmentExpression>().Where(a => a.Left is MemberExpression
                { Object: Identifier { Name: "module" }, Property: Identifier { Name: "exports" }, Computed:false }).ToArray();
        if (exports.Length != 1 || exports[0].Operator != Acornima.Operator.Assignment || exports[0].Right is not ObjectExpression table)
            throw new InvalidDataException("请按模板使用一次 module.exports = { … } 导出同步方法。");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in table.Properties)
        {
            if (item is not Property { Kind: PropertyKind.Init, Computed:false, Key: Identifier key } property ||
                property.Value is not (FunctionExpression { Async:false, Generator:false } or ArrowFunctionExpression { Async:false }) ||
                !names.Add(key.Name) || !domain.Contract.Methods.Any(m => m.Name == key.Name))
                throw new InvalidDataException($"第 {item.Location.Start.Line} 行需要接口声明的同步方法，不可重复。");
        }
        var missing = domain.Contract.Methods.Where(m => !names.Contains(m.Name)).Select(m => m.Name).ToArray();
        if (missing.Length != 0) throw new InvalidDataException("缺少方法 " + string.Join("、", missing));
        var plugins = BuiltInDriver.Create(name, driver.Source, domain.Contract, domain.Service!, driver.Id, driver.Version);
        _ = new ModuleGraph(new("", "", "", Plugins:plugins));
    }
}
