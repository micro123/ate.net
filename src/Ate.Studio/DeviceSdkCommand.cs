using System.Text;
using System.Text.Json;
using Ate.Devices;
using Ate.Simulation;
using SimpleSharp.TestEngine.CodeGen;

namespace Ate;

/// <summary>Generates declarations from a template or local device definition without executing drivers.</summary>
internal static class DeviceSdkCommand
{
    internal static int Run(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                foreach (var item in SimulationRuntime.Domains)
                    Console.WriteLine($"{SimulationRuntime.Template(item)}  {item.Contract.Identity.Id} v{item.Contract.Identity.Version}");
                return 0;
            }
            if (args is not [var template, var destination] || string.IsNullOrWhiteSpace(destination))
                throw new ArgumentException("用法  --device-sdk <模板或 .atedevice 文件> <新目录>");
            var domain = template.EndsWith(".atedevice", StringComparison.OrdinalIgnoreCase)
                ? LineDefinition.Import(RunPackage.ReadSnapshot(template, LineDefinition.MaxBytes, default)).Domain
                : SimulationRuntime.Domains.SingleOrDefault(d => SimulationRuntime.Template(d) == template)
                    ?? throw new InvalidDataException("未知设备模板。运行 --device-sdk 查看清单。");
            string path = Path.GetFullPath(destination);
            Export(domain, path);
            Console.WriteLine(path);
            return 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    internal static void Export(DeviceDomain domain, string directory)
    {
        if (Directory.Exists(directory) || File.Exists(directory)) throw new IOException("导出目录已存在。");
        var sources = ContractSdk.FromDevice(domain.Contract).Generate();
        var declarations = domain.Family?.Operations.ToDictionary(op => op.Method);
        // Keep the previous descriptor intact for built-in templates and Visual/5 devices.
        string template = SimulationRuntime.Template(domain);
        object metadata = domain.ReaderVersion < 6 ? new
        {
            Template = template,
            Contract = domain.Contract.Identity,
            Operations = domain.Primitives.Select(p => new
            {
                Method = p.Method.Name, p.Title, p.Minimum, p.Maximum, p.Default, p.DecimalPlaces,
                Fields = p.Form?.Fields.Select(f => new { f.Path, f.Title, f.Integer, f.Default })
            })
        } : new
        {
            Template = template,
            Contract = domain.Contract.Identity,
            Models = domain.Family?.Models,
            Common = domain.Family?.Common,
            domain.MaxWaveSlot,
            Operations = domain.Primitives.Select(p => new
            {
                Method = p.Method.Name, p.Title, p.Minimum, p.Maximum, p.Default, p.DecimalPlaces, p.Options, p.WaveSlot,
                Required = declarations?[p.Method.Name].Required,
                OnlyOn = declarations?[p.Method.Name].OnlyOn is { IsDefault:false } ids ? ids.ToArray() : null,
                Fields = p.Form?.Fields.Select(f => new { f.Path, f.Title, f.Integer, f.Default })
            })
        };
        string settings = JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true });
        Directory.CreateDirectory(directory);
        void Write(string name, string content)
        {
            using var output = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(Encoding.UTF8.GetBytes(content));
        }
        Write("Contract.cs", sources.CSharp);
        Write("contract.pyi", sources.Python);
        Write("contract.d.ts", sources.TypeScript);
        Write("contract.js", sources.JavaScript);
        Write("contract.md", sources.Markdown);
        Write("contract.json", sources.Schema);
        Write("ate-template.json", settings);
    }
}
