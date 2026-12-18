using Ate.Power;
using Ate.Scripts;
using SimpleSharp.TestEngine;

internal static class VoltageSourceChecks
{
    internal static TestPlanDefinition Plan(double tolerance, string unit = "V") => new()
    {
        Id = "source-test",
        Main = new()
        {
            Id = "check", TypeId = "power.source.check",
            Arguments = new Dictionary<string, TestBinding>
            {
                ["voltage"] = new(TestBindingSource.Literal, TestValue.Numeric(5, unit)),
                ["tolerance"] = new(TestBindingSource.Literal, TestValue.Numeric(tolerance, "V"))
            }
        }
    };

    public static async Task Run(string root)
    {
        if (ScriptWorker.ReadDeviceFrame(new StringReader("one\ntwo\n")) != "one") throw new Exception("Worker crossed frame boundary.");
        try { ScriptWorker.ReadDeviceFrame(new StringReader(new string('x', 524288))); throw new Exception("Oversized frame accepted."); }
        catch (InvalidDataException) { }
        try { ScriptWorker.ReadDeviceFrame(new StringReader("partial")); throw new Exception("Partial frame accepted."); }
        catch (EndOfStreamException) { }
        Directory.CreateDirectory(root);
        var folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Power", "VoltageSource");
        var package = Path.Combine(root, "source.ateplugin");
        PluginCatalog.Pack(folder, package);
        var plugin = PluginCatalog.Inspect(package).Package;
        var contract = VoltageSource.Contract.Identity;
        var plugins = new PluginLock([new(plugin, "driver")]);
        var script = new ScriptDeviceExtension(plugins, plugin.Plugin.Id, contract);
        var domain = new PowerExtension();
        var managed = new ManagedSource();
        var registry = TestRegistry.Create(script, managed, domain, new OtherDomain());
        var plan = registry.Compile(Plan(0.02));
        if (registry.DeviceImplementations.Count != 2 || registry.DeviceInterfaces.Single().Identity != contract ||
            plan.StepContracts["main"].RequiredDeviceInterfaces["source"] != contract ||
            plan.Outputs.Single().DomainType != VoltageSource.Reading.Identity)
            throw new Exception("Missing source contract.");
        try { registry.Compile(Plan(1, "A")); throw new Exception("Amperes accepted as volts."); }
        catch (TestPlanException e) when (e.Code == TestPlanError.IncompatibleBinding) { }
        var consumer = new TestStepDefinition
        {
            Id = "consume", TypeId = "other.consume", DependsOn = ["check"],
            Arguments = new Dictionary<string, TestBinding>
            {
                ["reading"] = new(TestBindingSource.Output, Step: "check", Name: "reading")
            }
        };
        try
        {
            registry.Compile(new()
            {
                Id = "wrong-domain", Main = new() { Id = "main", Kind = TestNodeKind.Sequence, Children = [Plan(0.02).Main, consumer] }
            });
            throw new Exception("Structurally equal but unrelated domain types were accepted.");
        }
        catch (TestPlanException e) when (e.Code == TestPlanError.IncompatibleBinding && e.Path == "main/consume/reading") { }
        try { _ = new ScriptDeviceExtension(plugins, plugin.Plugin.Id, contract with { Version = 2 }); throw new Exception("Wrong version accepted."); }
        catch (InvalidDataException) { }

        ScriptDeviceExtension Variant(string file, string find, string replace, string grant = "driver")
        {
            var manifest = plugin.Plugin;
            var original = manifest.Files[manifest.Files.IndexOf(file)].Text;
            if (!original.Contains(find)) throw new Exception("Fixture changed.");
            var changed = PluginCatalog.Seal(manifest with
            {
                Roles = "items,driver", Files = manifest.Files.Replace(manifest.Files.IndexOf(file), original.Replace(find, replace))
            });
            return new(new PluginLock([new(changed, grant)]), manifest.Id, contract);
        }
        try { Variant("source.js", "0.01", "0.02", "items"); throw new Exception("Missing driver grant accepted."); }
        catch (InvalidDataException) { }
        try
        {
            TestRegistry.Create(domain, Variant("device-interface.json", "enableOutput", "wrongName"));
            throw new Exception("Missing method accepted.");
        }
        catch (TestPlanException e) when (e.Code == TestPlanError.DeviceInterfaceMismatch) { }

        await using var data = new TestDataStore(Path.Combine(root, "results"));
        await using var host = new TestEngineHost(registry, data);
        foreach (var (id, provider) in new[] { ("CSharp", "managed"), ("JavaScript", script.ProviderId) })
        {
            host.Devices.Add(new(id, provider, 1, new Dictionary<string, TestValue>()));
            await host.Devices.ConnectAsync(id);
            host.ConfigureStation(new(id, [new("source", id)]));
            var ticket = host.Submit(id, "demo", plan);
            var result = await ticket.Completion;
            CheckRun(result, TestVerdict.Pass);
            var saved = TestHistory.Open(data, ticket.Id);
            if (saved.PlanHash != plan.ContentId || !saved.Outputs["reading"].Equals(result.Outputs["reading"]))
                throw new Exception("Measurement archive mismatch.");
            Console.WriteLine($"{id} · {saved.Outputs["reading"].Fields["voltage"]} · {saved.Verdict} · output disabled and checked");
        }
        CheckRun(await host.Submit("JavaScript", "tight", registry.Compile(Plan(0.001))).Completion, TestVerdict.Fail);
        if (managed.Enabled) throw new Exception("Managed source left on.");
        await RejectDriver("missing", Variant("source.js", "enableOutput()", "noSuchMethod()"), true);
        await RejectDriver("malformed", Variant("source.js", "setpoint - 0.01", "'bad'"), false);
        await RejectDriver("stuck", Variant("source.js", "enabled = false; return", "enabled = true; return"), false);
        Console.WriteLine("Voltage source contract: interchangeable drivers, version, units, grants, method checks, Fail and invalid responses passed.");

        async Task RejectDriver(string id, ScriptDeviceExtension driver, bool atConnect)
        {
            var invalid = TestRegistry.Create(domain, driver);
            await using var store = new TestDataStore(Path.Combine(root, id));
            await using var engine = new TestEngineHost(invalid, store);
            engine.Devices.Add(new(id, driver.ProviderId, 1, new Dictionary<string, TestValue>()));
            try { await engine.Devices.ConnectAsync(id); }
            catch (InvalidDataException e) when (atConnect && e.Message.Contains("Missing driver method")) { return; }
            if (atConnect) throw new Exception("Missing export accepted.");
            engine.ConfigureStation(new(id, [new("source", id)]));
            var failed = await engine.Submit(id, "invalid", invalid.Compile(Plan(0.02))).Completion;
            if (failed.State != TestRunState.Error || !engine.Resources.Snapshot().Any(r => r.Quarantined))
                throw new Exception($"Invalid driver {id} was not isolated: {failed.State} / {failed.Verdict}.");
        }
    }

    internal static void CheckRun(TestRunResult result, TestVerdict verdict)
    {
        if (result.State != TestRunState.Completed || result.Verdict != verdict || !result.Simulation ||
            !result.EvidenceComplete || !result.Outputs["reading"].Fields["voltage"].Equals(TestValue.Numeric(4.99, "V")) ||
            !result.Operations!.Select(o => o.Operation).SequenceEqual(["setVoltage", "enableOutput", "readback", "disableOutput", "readback"]) ||
            result.Operations!.Any(o => o.StateKnown != true || !o.CallbackReturned))
            throw new Exception($"Unexpected source result {result.State}/{result.Verdict}: " +
                string.Join(" ", result.Errors.Concat(result.Steps.SelectMany(s => s.Diagnostics))));
    }

    private sealed class OtherDomain : ITestEngineExtension
    {
        public TestExtensionId Identity { get; } = new("sample.other", 1);
        public void Register(TestExtensionBuilder builder)
        {
            var other = VoltageSource.Reading with { Identity = new("other.reading", 1) };
            builder.RegisterDomainType(other);
            builder.RegisterStep(new("other.consume", 1, [other.Port("reading")], [], () => throw new Exception()));
        }
    }

    private sealed class ManagedSource : ITestEngineExtension, ITestDeviceProvider, ITestDeviceSession
    {
        public TestExtensionId Identity { get; } = new("sample.csharp", 1);
        public bool Enabled;
        private double _voltage;
        private static readonly string[] Methods = ["setVoltage", "enableOutput", "readback", "disableOutput"];
        public void Register(TestExtensionBuilder builder) =>
            builder.ImplementDeviceInterface("managed", 1, VoltageSource.Contract.Identity, Methods, _ => this);
        public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition device, CancellationToken token) =>
            Task.FromResult<ITestDeviceSession>(this);
        TestDeviceIdentity ITestDeviceSession.Identity => new("managed-source", "simulation", Methods.ToHashSet(), true);
        public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(!Enabled);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
        {
            var output = new Dictionary<string, TestValue>();
            switch (operation)
            {
                case "setVoltage": _voltage = inputs["voltage"].Number; break;
                case "enableOutput": Enabled = true; break;
                case "disableOutput": Enabled = false; break;
                case "readback":
                    output["reading"] = TestValue.Record(new Dictionary<string, TestValue>
                    {
                        ["voltage"] = TestValue.Numeric(Enabled ? _voltage - 0.01 : 0, "V"), ["enabled"] = TestValue.Bool(Enabled)
                    });
                    break;
                default: throw new NotSupportedException(operation);
            }
            return Task.FromResult<IReadOnlyDictionary<string, TestValue>>(output);
        }
    }
}
