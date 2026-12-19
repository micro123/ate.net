using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Ate;
using Ate.Devices;
using Ate.Extensions;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    internal static async Task DeviceExtensions(string root)
    {
        Directory.CreateDirectory(root);
        var store = DeviceExtensionStore.Local;
        var original = SimulationRuntime.FromBench(BenchSettings.Default());
        var role = original.DeviceRoles![0];
        var v1 = (role.Driver with { Id = "fixture-source", Source = role.Driver.Source + "\n// driver A" }).Seal();
        var v2 = (v1 with { Version = "1.1.0", Source = v1.Source + "\n// driver B" }).Seal();
        var pkg = DriverPackage.Create(v1);
        var file = Path.Combine(root, "source.ateext");
        pkg.Save(file);
        var inspected = DriverPackage.Read(file);
        Check(inspected.Driver == v1 && inspected.Requires.Select(r => r.Id)
            .ToHashSet().SetEquals(["ate.device-host","ate.script-worker","ate.communication","ate.scpi","ate.power"]),
            "exact transitive dependencies");
        Reject(() => DriverPackage.Create(role.Driver));
        var missingImport = (v1 with { Source = "require('./missing.js');\n" + v1.Source }).Seal();
        Reject(() => DriverPackage.Create(missingImport));
        Reject(() => DriverPackage.Create((v1 with { Source = "module.exports = {};" }).Seal()));
        Reject(() => DriverPackage.Create((v1 with { Source = v1.Source.Replace("readback()", "get readback()") }).Seal()));
        Reject(() => DriverPackage.Create((v1 with { Source = v1.Source.Replace("module.exports =", "module.exports ||=") }).Seal()));
        // A file prepared outside Studio with a correct digest must go through the same static checks.
        var badPackage = pkg with { Driver = missingImport };
        badPackage = badPackage with { Checksum = Ate.Scripts.PluginPackage.Hash(new
            { badPackage.Format, badPackage.Driver, badPackage.Requires }) };
        var badFile = Path.Combine(root, "dependency.ateext");
        File.WriteAllBytes(badFile, JsonSerializer.SerializeToUtf8Bytes(badPackage));
        Reject(() => DriverPackage.Read(badFile));
        Reject(() => store.Update(c => c.Install(badPackage)));
        Reject(() => DeviceModules.Resolve([new("a",1)], [new(new("a",1),"A",[new("b",1)],[]),
            new(new("b",1),"B",[new("a",1)],[])]));
        Reject(() => DeviceModules.Resolve([new("a",2)], [new(new("a",1),"A",[],[])]));
        Reject(() => DeviceModules.Resolve([new("a",1)], [new(new("a",1),"A",[],[]),new(new("a",1),"B",[],[])]));
        var altered = Path.Combine(root, "altered.ateext");
        File.WriteAllText(altered, File.ReadAllText(file).Replace("fixture-source", "changed"));
        Reject(() => DriverPackage.Read(altered));
        File.WriteAllText(altered, File.ReadAllText(file).Insert(1,"\"Grant\":3,"));
        Reject(() => DriverPackage.Read(altered));
        var engine = "Ate.Runner.Headless";
        async Task<string> Command(int code, params string[] args)
        {
            var info = new ProcessStartInfo(Binary(engine)) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8 };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            using var child = Process.Start(info)!;
            var text = child.StandardOutput.ReadToEndAsync();
            var error = child.StandardError.ReadToEndAsync();
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25)); }
            finally { if (!child.HasExited) { child.Kill(true); await child.WaitForExitAsync(); } }
            var message = (await text) + (await error);
            Check(child.ExitCode == code, "extension command " + child.ExitCode + " " + message);
            return message;
        }
        var missingModule = await Command(2, "--device-extensions", "install", badFile);
        Check(missingModule.Contains("missing.js") && store.Read().Installed.Length == 0, "missing script file at install");
        var audit = await Command(0, "--device-extensions", "inspect", file);
        Check(audit.Contains(v1.Digest) && !audit.Contains("driver A") && store.Read().Installed.Length == 0, "inspect only");
        await Command(0, "--device-extensions", "install", file);
        var catalog = store.Read();
        Check(catalog.Installed is [{ Grant:DeviceAudience.None }] && catalog.Selected.Length == 0, "install inert");
        Reject(() => catalog.Authorize(v1, DeviceAudience.Studio));
        Reject(() => catalog.Install(DriverPackage.Create((v1 with { Source = v1.Source + " " }).Seal())));
        Reject(() => catalog.Enable(v1.Digest, DeviceAudience.None));
        var project = original with { DeviceRoles = [role with { Driver = v1 }] };
        var path = RunPackage.Publish(root, project);
        var wiring = Path.Combine(root, "single.atestations");
        DeviceStations("uart", ["A"]).Save(wiring);
        var storage = Path.Combine(root, "headless");
        string[] run = ["--stations", wiring, "--run", path, storage, "ITEM-1"];
        var denied = await Command(2, run);
        Check(denied.Contains("授权") && !Directory.Exists(storage), "no Runner authority at install");
        await Command(0, "--device-extensions", "enable", v1.Digest, "studio");
        Check((await Command(2, run)).Contains("授权"), "Studio does not grant Runner");
        var draft = await VisualRun.Execute(root, project, [new("A","STUDIO")], default);
        Check(draft.Results.Single().Verdict == TestVerdict.Pass, "approved Studio");
        await Command(0, "--device-extensions", "enable", v1.Digest, "runner");
        await Command(0, run);
        Reject(() => store.Read().Authorize(v1, DeviceAudience.Studio));
        Check(store.Read().Available(DeviceAudience.Runner).Single() == v1, "only selected and approved versions available");
        Console.WriteLine("Device extensions · isolated installation · separate Studio/Runner grants verified with Headless");

        store.Update(c => c.Install(DriverPackage.Create(v2)).Enable(v1.Digest, DeviceAudience.Both));
        var frozen = RunPackage.Open(path).WithStations(StationProfile.Read(wiring));
        var result = await frozen.RunAsync(root, [new("A","OLD")], default, admitted: () =>
            store.Update(c => c.Enable(v2.Digest, DeviceAudience.Both)));
        Check(result.Results[0].Steps.First().Outputs["driverDigest"].Text == v1.Digest, "execution selection frozen at admission");
        Reject(() => store.Read().Authorize(v1, DeviceAudience.Runner));
        var again = RunPackage.Open(path);
        Check(again.PackageId == frozen.PackageId, "historical parsing independent of active version");
        var archived = await new RunArchive(root).ReadAsync(new(result.Id, result.Results[0].StationRunId));
        Check(archived.IntegrityVerified && archived.Snapshot!.DeviceRoles!.Single().Driver == v1, "frozen history");
        store.Update(c => c.Rollback(v2.Digest)).Authorize(v1, DeviceAudience.Runner);
        Reject(() => store.Update(c => c.Remove(v1.Digest)));
        store.Update(c => c.Disable(v2.Digest));
        Reject(() => store.Update(c => c.Rollback(v1.Digest)));
        await Command(0, "--device-extensions", "module", "ate.communication", "off");
        Reject(() => store.Read().Authorize(v1, DeviceAudience.Runner));
        Reject(() => store.Read().Authorize(role.Driver, DeviceAudience.Studio));
        var missing = await Command(2, run);
        Check(missing.Contains("ate.communication"), "dependency diagnostic");
        Reject(() => store.Update(c => c.Toggle("ate.scpi", true)));
        await Command(0, "--device-extensions", "module", "ate.communication", "on");
        await Command(0, "--device-extensions", "disable", v1.Digest);
        await Command(0, "--device-extensions", "remove", v1.Digest);
        await Command(0, "--device-extensions", "remove", v2.Digest);
        Check(store.Read().Installed.Length == 0, "uninstalled both versions");
        var throws = (v1 with { Source = "throw new Error('INIT_PRIVATE');\n" + v1.Source }).Seal();
        store.Update(c => c.Install(DriverPackage.Create(throws)).Enable(throws.Digest, DeviceAudience.Runner));
        var testPath = RunPackage.Publish(root, project with { DeviceRoles = [role with { Driver = throws }] });
        var diagnostic = await Command(2, "--stations", wiring, "--run", testPath, Path.Combine(root, "initialization"), "ITEM-2");
        Check(!diagnostic.Contains("INIT_PRIVATE") && diagnostic.Length > 0, "initialization output leaked");
        store.Update(c => c.Disable(throws.Digest).Remove(throws.Digest));
        var index = Path.Combine(root, "device-extensions", "catalog.json");
        File.WriteAllText(index, File.ReadAllText(index).Replace("\"Disabled\":[]", "\"Disabled\":[{\"Id\":\"ate.power\",\"Version\":1}]"));
        Reject(() => store.Read());
        Console.WriteLine("Tamper, dependency drift, disabled services, pinning, rollback, revocation and removal passed");
    }
}
