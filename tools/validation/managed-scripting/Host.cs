using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Ate.Power;
using SimpleSharp.TestEngine;

internal static class Host
{
    public static async Task Main(string[] args)
    {
        if (args.Length is not (1 or 3)) throw new ArgumentException("Expected a build directory and optional Python executable and meter.");
        var bin = args[0];
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            name.Name is "SimpleSharp.Core" or "SimpleSharp.TestEngine" or "Ate.Power"
                ? context.LoadFromAssemblyPath(Path.Combine(bin, name.Name + ".dll")) : null;

        var runtime = Path.Combine(bin, "Ate.Checks.runtimeconfig.json");
        foreach (var driver in args.Length == 3 ? new[] { "CSharp", "Python" } : ["CSharp"])
        {
            await using var meter = driver == "CSharp" ? new Child(runtime, "meter") : new Child(runtime, "meter", args[1], args[2]);
            // Run the post-cancellation test on the same host, connections and driver process.
            var root = Path.Combine(AppContext.BaseDirectory, "runs", Guid.NewGuid().ToString("N"));
            await VerifyDriver(meter, runtime, driver, root);
            Directory.Delete(root, recursive: true);
        }
        if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name is
            "Meter" or "LoadSweep" or "BenchSdk" or "Microsoft.CodeAnalysis" or "Microsoft.CodeAnalysis.CSharp" or "Jint"))
            throw new InvalidOperationException("Script, compiler or JS runtime leaked into the validation host.");
        Console.WriteLine("Host assembly boundary verified.");
    }

    private static async Task VerifyDriver(Child meter, string runtime, string driver, string root)
    {
        using var interrupt = new CancellationTokenSource();
        var fixture = new Simulation(meter);
        var step = new Sweep(runtime, interrupt);
        var registry = TestRegistry.Create(new PowerExtension(), new ElectronicLoad(), new DcMultimeter(), fixture, step);
        await using var data = new TestDataStore(root);
        await using var host = new TestEngineHost(registry, data);
        foreach (var role in Simulation.Contracts.Keys)
        {
            host.Devices.Add(new(role, role, 1, new Dictionary<string, TestValue>()));
            await host.Devices.ConnectAsync(role);
        }
        host.ConfigureStation(new("A", Simulation.Contracts.Keys.Select(r => new TestDeviceRole(r, r)).ToArray()));
        foreach (var test in new[] { "normal", "overload", "cancel", "recovery" })
            await Verify(host, registry, data, fixture, driver, test, interrupt.Token);
    }

    private static async Task Verify(TestEngineHost host, TestRegistry registry, TestDataStore data, Simulation fixture,
        string driver, string test, CancellationToken interrupt)
    {
        var cancel = test == "cancel";
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel ? interrupt : CancellationToken.None);
        stop.CancelAfter(TimeSpan.FromSeconds(20));
        double last = test == "overload" ? 2 : 1;
        var plan = registry.Compile(new TestPlanDefinition
        {
            Id = "typed-sweep", RetainResourcesForRun = true,
            Main = new()
            {
                Id = "sweep", TypeId = "example.scan", Timeout = TimeSpan.FromSeconds(15),
                Arguments = new Dictionary<string, TestBinding>
                {
                    ["last"] = new(TestBindingSource.Literal, TestValue.Numeric(last, "A")),
                    ["interrupt"] = new(TestBindingSource.Literal, TestValue.Bool(cancel))
                }
            }
        });
        var ticket = host.Submit("A", driver + "-" + test, plan, cancellationToken: stop.Token);
        var run = await ticket.Completion.WaitAsync(TimeSpan.FromSeconds(25));
        var history = TestHistory.Open(data, ticket.Id);
        Console.WriteLine($"{driver,-7} {test,-8} {run.State}/{run.Verdict}  operations={run.Operations?.Count}  off={fixture.Off}");
        if (!run.Simulation || !fixture.Off || history.State != run.State || history.Verdict != run.Verdict ||
            history.PlanHash != plan.ContentId || run.Operations == null ||
            !run.Operations.TakeLast(4).Select(o => o.Operation).SequenceEqual(["disableInput", "disableOutput", "readLoad", "readback"]) ||
            run.Operations.Any(o => !o.CallbackReturned || o.StateKnown != true) || host.Resources.Snapshot().Any(r => r.Quarantined))
            throw new Exception("Unverified run or cleanup: " + string.Join(" ", run.Errors.Concat(run.Steps.SelectMany(s => s.Diagnostics))));
        if (test == "cancel")
        {
            if (run.State != TestRunState.Cancelled || run.Verdict != TestVerdict.Indeterminate)
                throw new Exception("Expected cancellation without a final verdict.");
            return;
        }
        var expected = test == "overload" ? TestVerdict.Fail : TestVerdict.Pass;
        if (!run.EvidenceComplete || !history.EvidenceComplete || run.State != TestRunState.Completed || run.Verdict != expected)
            throw new Exception("Wrong verdict or missing evidence.");
        Compare("volts", "V", [4.99, 4.975, last == 1 ? 4.96 : 4.93]);
        Compare("amps", "A", [0, 0.5, last]);
        Compare("watts", "W", [0, 2.4875, last == 1 ? 4.96 : 9.86]);

        void Compare(string key, string unit, double[] samples)
        {
            var stored = history.Outputs[key];
            if (!stored.Equals(run.Outputs[key]) || stored.Items.Count != samples.Length ||
                stored.Items.Where((v, n) => v.Unit != unit || Math.Abs(v.Number - samples[n]) > 1e-9).Any())
                throw new Exception("Wrong measurement " + key);
        }
    }
}
