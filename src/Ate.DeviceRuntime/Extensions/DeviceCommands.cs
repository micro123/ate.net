using System.Text.Json;
using Ate.Simulation;

namespace Ate.Extensions;

internal static class DeviceCommands
{
    internal static int Run(string[] args)
    {
        try
        {
            var store = DeviceExtensionStore.Local;
            DeviceCatalog catalog;
            switch (args)
            {
                case ["list"]: catalog = store.Read(); break;
                case ["pack-leases", var definition, var id, var version, var output]:
                    var type = LineDefinition.Import(RunPackage.ReadSnapshot(definition, LineDefinition.MaxBytes, default));
                    var draft = DriverDraft.New(type.Domain) with { Id = id, Release = version };
                    var requested = DriverPackage.Create(draft.Check(), requestLeases:true);
                    requested.Save(output);
                    Console.WriteLine(requested.Driver.Digest);
                    return 0;
                case ["inspect", var file]:
                    var inspected = DriverPackage.Read(file);
                    Console.WriteLine(JsonSerializer.Serialize(new { inspected.Driver.Id, inspected.Driver.Version,
                        inspected.Driver.Digest, inspected.Driver.Interface, inspected.Driver.Service, inspected.Requires,
                        inspected.Driver.RequestLeases, Leases = inspected.Driver.Domain.Leases(inspected.Driver, inspected.Driver.Domain.DefaultLink) }));
                    return 0;
                case ["install", var file]:
                    var package = DriverPackage.Read(file);
                    catalog = store.Update(c => c.Install(package));
                    break;
                case ["enable" or "leases", var digest, var role]:
                    var grant = role switch
                    {
                        "studio" => DeviceAudience.Studio, "runner" => DeviceAudience.Runner, "both" => DeviceAudience.Both,
                        "none" when args[0] == "leases" => DeviceAudience.None,
                        _ => throw new InvalidDataException("授权范围应为 studio、runner 或 both。分时授权可使用 none 撤销。")
                    };
                    catalog = store.Update(c => args[0] == "leases" ? c.GrantLeases(digest, grant) : c.Enable(digest, grant));
                    break;
                case ["disable", var digest]: catalog = store.Update(c => c.Disable(digest)); break;
                case ["rollback", var digest]: catalog = store.Update(c => c.Rollback(digest)); break;
                case ["remove", var digest]: catalog = store.Update(c => c.Remove(digest)); break;
                case ["module", var module, "on" or "off"]:
                    catalog = store.Update(c => c.Toggle(module, args[2] == "on"));
                    break;
                default: throw new ArgumentException("--device-extensions list | pack-leases TYPE ID VERSION FILE | inspect FILE | install FILE | enable DIGEST studio|runner|both | leases DIGEST studio|runner|both|none | disable|rollback|remove DIGEST | module ID on|off");
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Modules = DeviceModules.All.Select(m => new { m.Identity, m.Title, m.Requires, m.Capabilities, m.Fixed,
                    Enabled = !catalog.Disabled.Contains(m.Identity) }),
                Drivers = catalog.Installed.Select(i => new { i.Driver.Id, i.Driver.Version, i.Driver.Digest,
                    i.Driver.Interface, i.Package.Requires, Audience = i.Grant.ToString(), Active = catalog.Active(i.Driver),
                    i.Driver.RequestLeases, LeaseAudience = i.LeaseGrant.ToString(),
                    Missing = i.Package.Requires.Where(catalog.Disabled.Contains) })
            }));
            return 0;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
    }
}
