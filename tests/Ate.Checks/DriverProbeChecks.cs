using Ate.Extensions;
using Ate.Scripts;
using Ate.Simulation;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.CodeGen;
using SimpleSharp.Scripting.CSharp;

internal static partial class StationChecks
{
    internal static async Task DriverMethods(string root)
    {
        Directory.CreateDirectory(root);
        var data = Path.Combine(root, "drivers");
        var declarations = new List<CSharpSource>();
        foreach (var domain in SimulationRuntime.ScriptDomains)
        {
            var draft = DriverDraft.New(domain);
            var sdk = ContractSdk.FromDevice(domain.Contract);
            string destination = Path.Combine(root, "sdk", draft.Id);
            Ate.DeviceSdkCommand.Export(domain, destination);
            Check(Directory.GetFiles(destination).Length == 7 &&
                File.ReadAllText(Path.Combine(destination, "contract.json")) == sdk.Generate().Schema, "consistent SDK files");
            declarations.Add(new(draft.Id + ".cs", File.ReadAllText(Path.Combine(destination, "Contract.cs"))));
            var file = Path.Combine(root, draft.Id + ".atebench");
            draft.Save(file);
            Check(DriverDraft.Open(File.ReadAllBytes(file)) == draft, domain.Title);
            var package = DriverPackage.Create(draft.Check());
            var packed = Path.ChangeExtension(file, "ateext");
            package.Save(packed);
            Check(DriverPackage.Read(packed).Driver == package.Driver, "round trip");
            Reject(() => DeviceExtensionStore.Local.Read().Authorize(package.Driver, DeviceAudience.Studio));
            Reject(() => (draft with { Source = "module.exports = {}" }).Check());
            Reject(() => (draft with { Source = "module.exports = { async " + draft.Method + "() {} }" }).Check());
            Reject(() => (draft with { Source = "module.exports = {" }).Check());
            Reject(() => (draft with { Release = "1" }).Check());
            Reject(() => (draft with { Input = (domain.Primitives[0].Maximum ?? 99) + 1 }).Check());
            foreach (var method in domain.Primitives)
            {
                var declaration = sdk.Methods.Single(m => m.WireName == method.Method.Name);
                var inputs = method.Arguments(method.Default, method.Form?.Default);
                Check(declaration.Inputs.Resolve(inputs).Count == inputs.Count, "SDK form and runtime agreement");
                var probe = new DriverProbe(draft with { Method = method.Method.Name, Input = method.Default, Settings = method.Form?.Default });
                var result = await probe.RunAsync(data, false, default);
                Check(result.Passed && result.Result!.Simulation && result.Result.Operations![0].Operation == method.Method.Name &&
                    !result.Enabled && !result.Isolated && result.Log.Contains(" ms") && !result.Log.Contains("MEAS:") &&
                    !result.Log.Contains("01030000") && !result.Log.Contains("OUTP"),
                    method.Method.Name + " " + result.Summary + " " + result.Log);
                if (method.Protect) Check(result.Result!.Operations!.Count == 3, "trusted cleanup for " + method.Method.Name);
            }
        }
        var module = CSharpCompiler.Compile(new CSharpModuleOptions { AssemblyName = "DeviceContracts", WarningsAsErrors = true },
            declarations, CSharpReference.ForRuntime());
        Check(module.Diagnostics.Count == 0, "generated C# declarations compile together");
        Console.WriteLine($"{SimulationRuntime.ScriptDomains.Length} templates · {SimulationRuntime.ScriptDomains.Sum(d => d.Primitives.Length)} typed methods · approved cleanup · method and package checks · redacted by default");
        var source = DriverDraft.New(SimulationRuntime.Source);
        var brokenInit = source with { Source = "throw new Error('PRIVATE_SENTINEL');\n" + source.Source };
        var startup = await new DriverProbe(brokenInit).RunAsync(data, true, default);
        Check(!startup.Passed && !startup.Log.Contains("PRIVATE_SENTINEL") && startup.Log.Contains(brokenInit.DebugFile),
            "initialization diagnostics must be redacted and retain a location " + startup.Log);
        var explicitTrace = await new DriverProbe(brokenInit).RunAsync(data, true, default, DriverView.Text);
        Check(!explicitTrace.Passed && explicitTrace.Log.Contains("PRIVATE_SENTINEL"), "local diagnostic opt-in");
        var brokenMethod = source with { Source = source.Source.Replace("return {};", "throw new Error('METHOD_PRIVATE');") };
        var methodError = await new DriverProbe(brokenMethod).RunAsync(data, false, default);
        Check(!methodError.Passed && !methodError.Log.Contains("METHOD_PRIVATE") && methodError.Log.Contains(brokenMethod.DebugFile),
            "method diagnostics must be redacted " + methodError.Log);
        Check(DriverDraft.Open(BenchSettings.Default().Save()).Input == 5, "v1 import");
        var broken = Path.Combine(root, "broken.atebench");
        (source with { Source = "bad {" }).Save(broken);
        Check(DriverDraft.Open(File.ReadAllBytes(broken)).Source == "bad {", "unfinished draft");
        var read = source with { Method = "readback", Input = 0 };
        var wrong = read with { Source = read.Source.Replace("{voltage, enabled}", "{voltage: false, enabled}") };
        var invalid = await new DriverProbe(wrong).RunAsync(data, false, default);
        Check(!invalid.Passed && invalid.Isolated, "return type");
        var load = DriverDraft.New(SimulationRuntime.Load);
        var stuck = load with { Method = "enableInput", Input = 0, Link = new("uart", Fault:"stuckon") };
        var fault = await new DriverProbe(stuck).RunAsync(data, false, default);
        Check(!fault.Passed && fault.Isolated && fault.Enabled, "failed cleanup " + fault.Log);
        var measure = DriverDraft.New(SimulationRuntime.Temperature);
        var hex = await new DriverProbe(measure).RunAsync(data, false, default, DriverView.Hex);
        Check(hex.Passed && hex.Log.Contains("010300000001840A") && hex.Log.Contains("01030200EB") &&
            hex.Summary.Contains("23.5"), "simulator frames " + hex.Log);
        var lines = new List<ScriptPause>();
        DebugPoint debug = new(new([new(source.DebugFile, 3)], ["voltage"]), async (pause, token) =>
        {
            lines.Add(pause);
            if (lines.Count == 1) await Task.Delay(8300, token);
            return lines.Count == 1 ? DebugAction.Over : DebugAction.Resume;
        });
        var single = await new DriverProbe(source).RunAsync(data, false, default, DriverView.Text, debug);
        Check(single.Passed && single.Log.Contains("VOLT 5") && lines.Select(p => p.Line).SequenceEqual([3,4]) &&
            lines[0].Variables.Contains("voltage") && lines[0].Watches[0].Contains('5'),
            "debug " + single.Summary + single.Log + string.Join(" ", lines));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        bool paused = false;
        var abort = new DebugPoint(source.DebugFile, 4, (p, token) =>
        {
            paused = true;
            stop.Cancel();
            return Task.FromResult(false);
        });
        var canceled = await new DriverProbe(source).RunAsync(data, false, stop.Token, debug:abort);
        Check(paused && !canceled.Passed && !canceled.Enabled && canceled.Result!.Operations!.Any(o => o.Operation == "disableOutput"),
            "cancel at pause " + canceled.Log);
        Check((await new DriverProbe(source).RunAsync(data, false, default)).Passed, "new simulator after shutdown");
        Console.WriteLine("Real Worker pauses > 8 s · step over · watches · cancel while paused · isolation · fresh session · text and hex in memory");
    }
}
