using Ate.Power;
using Ate.Scripts;
using Ate.Simulation;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

internal static class CommunicationChecks
{
    internal static async Task Run(string root)
    {
        var definition = VoltageSourceChecks.Plan(0.02);
        var source = BuiltInDriver.Read("source");
        foreach (short raw in new short[] { 235, -123 })
        {
            var (result, quarantined) = await TemperatureProbe.MeasureAsync(Path.Combine(root, "probe-" + raw), raw);
            if (quarantined || result.State != TestRunState.Completed || !result.EvidenceComplete ||
                !result.Outputs["temperature"].Equals(TestValue.Numeric(raw / 10d, "degC")))
                throw new Exception("Bad temperature: " + string.Join(" ", result.Errors));
        }
        foreach (var fault in new[] { "crc", "short", "write" })
        {
            var (result, quarantined) = await TemperatureProbe.MeasureAsync(Path.Combine(root, fault), 235,
                fault == "crc", fault == "short", fault == "write" ? BuiltInDriver.Read("temperature").Replace("[1, 3,", "[1, 6,") : null);
            if (!quarantined || result.State != TestRunState.Error) throw new Exception("Invalid sensor response accepted.");
        }
        Console.WriteLine("UART · 23.5 / -12.3 °C · invalid CRC, partial response and write rejected");
        foreach (var (name, script, tcp) in new[] { ("managed-tcp", false, true), ("script-tcp", true, true), ("script-uart", true, false) })
        {
            await using var bench = new DeviceBench(Path.Combine(root, name), script, tcp, terminator: tcp ? "lf" : "crlf");
            await bench.ConnectAsync();
            var plan = bench.Registry.Compile(definition);
            var run = bench.Host.Submit("A", "unit", plan);
            var result = await run.Completion.WaitAsync(TimeSpan.FromSeconds(15));
            VoltageSourceChecks.CheckRun(result, TestVerdict.Pass);
            var report = await bench.ArchiveAsync(result, Path.Combine(root, "reports"));
            if (!TestReports.VerifyDelivery(report)) throw new Exception("Report receipt failed.");
            var saved = TestHistory.Open(bench.Data, run.Id);
            if (saved.PlanHash != plan.ContentId || !saved.Outputs["reading"].Equals(result.Outputs["reading"]) ||
                bench.Instrument.Enabled || bench.Trace.Count != 7 ||
                bench.Trace.Any(t => !result.Operations!.Any(o => o.OperationId == t.OperationId)))
                throw new Exception("Communication trace, shutdown or archive mismatch.");
            VoltageSourceChecks.CheckRun(await bench.Host.Submit("A", "tight", bench.Registry.Compile(VoltageSourceChecks.Plan(0.001))).Completion, TestVerdict.Fail);
            Console.WriteLine(name + " · 4.99 V · Pass / Fail · archived · off");
        }

        await using (var instrument = new SimulatedSource(false))
        {
            var services = BuiltInDriver.Bind(instrument.Profile, ScpiSource.Requirement);
            var plugins = BuiltInDriver.Create("source", source, VoltageSource.Contract, ScpiSource.Requirement);
            var original = plugins.Entries.Single().Plugin;
            PluginLock WithDependency(string value) => new([
                new(PluginCatalog.Seal(original with { Requires = "helper@1.0.0" }), "driver"),
                new(PluginCatalog.Seal(new("helper", "1.0.0", "helper.js", "driver", "",
                    new([new("helper.js", "module.exports = " + value)]))), "driver")]);
            var grant = new ScriptServiceGrant(WithDependency("1"), "sim-source", services, _ => throw new Exception("Early activation"));
            void Deny(PluginLock candidate, ScriptServiceGrant? approval)
            {
                try { _ = new ScriptDeviceExtension(candidate, "sim-source", VoltageSource.Contract.Identity, approval); }
                catch (InvalidDataException) { return; }
                throw new Exception("Unexpected service grant.");
            }
            Deny(plugins, null);
            Deny(WithDependency("2"), grant);
            Deny(plugins, grant with { ApprovedLock = plugins, PluginId = "other" });
            Deny(plugins, grant with { ApprovedLock = plugins, Plan = TestRegistry.Create().CompileServices([], new Dictionary<string, string>(), []) });
            Console.WriteLine("Authorization · missing grant, replaced dependency, entry and service mismatch rejected");
        }

        await using (var left = new SimulatedSource(true) { Fault = SourceFault.Hold })
        await using (var right = new SimulatedSource(false))
        {
            var plugins = BuiltInDriver.Create("source", source, VoltageSource.Contract, ScpiSource.Requirement);
            ScriptServiceGrant Bind(SimulatedSource device) => new(plugins, "sim-source",
                BuiltInDriver.Bind(device.Profile, ScpiSource.Requirement), r => new ScpiSource(r, device.Id, _ => { }));
            var driver = ScriptDeviceExtension.BindDevices(plugins, "sim-source", VoltageSource.Contract.Identity,
                new Dictionary<string, ScriptServiceGrant> { ["left"] = Bind(left), ["right"] = Bind(right) });
            var registry = TestRegistry.Create(new PowerExtension(), driver);
            await using var data = new TestDataStore(Path.Combine(root, "parallel"));
            await using var host = new TestEngineHost(registry, data);
            foreach (string device in new[] { "left", "right" })
            {
                host.Devices.Add(new(device, driver.ProviderId, 1, new Dictionary<string, TestValue>()));
                await host.Devices.ConnectAsync(device);
            }
            foreach (string station in new[] { "A", "B", "C" })
                host.ConfigureStation(new(station, [new("source", station == "C" ? "right" : "left")]));
            var plan = registry.Compile(definition);
            var first = host.Submit("A", "first", plan);
            await left.Measuring.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = host.Submit("B", "second", plan);
            try
            {
                VoltageSourceChecks.CheckRun(await host.Submit("C", "third", plan).Completion.WaitAsync(TimeSpan.FromSeconds(5)), TestVerdict.Pass);
                if (left.EnableCount != 1 || second.Completion.IsCompleted || !left.Enabled || right.Enabled)
                    throw new Exception("Station exclusion or independent execution failed.");
            }
            finally { left.Continue.TrySetResult(); }
            foreach (var run in new[] { first, second }) VoltageSourceChecks.CheckRun(await run.Completion, TestVerdict.Pass);
            Console.WriteLine("Three stations · shared source serialized · independent UART completed concurrently");
        }

        foreach (var fault in new[] { SourceFault.Late, SourceFault.Disconnect, SourceFault.Malformed, SourceFault.StuckOn,
            SourceFault.LostEnable, SourceFault.Hold })
            await Fault(fault.ToString(), fault, source);
        await Fault("worker-error", SourceFault.None, source.Replace("const voltage =", "throw new Error('worker failure'); const voltage ="));
        await Fault("denied", SourceFault.None, source.Replace("MEAS:VOLT?", "OTHER?"));
        await Fault("read-write", SourceFault.None, source.Replace("const voltage =", "scpi.command('OUTP ON'); const voltage ="));
        await Fault("forged", SourceFault.None, source.Replace("const voltage =", "return {reading:{voltage:5,enabled:true}}; const voltage ="));
        await Fault("changed", SourceFault.None, source.Replace("{voltage, enabled}", "{voltage:5, enabled}"));
        await Fault("wrong-setting", SourceFault.None, source.Replace("\"VOLT \" + voltage", "\"VOLT 8\""));
        await Fault("skipped", SourceFault.None,
            "module.exports={setVoltage(){return {}},enableOutput(){return {}},disableOutput(){return {}},readback(){return {reading:{voltage:5,enabled:true}}}};");

        async Task Fault(string name, SourceFault fault, string driver)
        {
            await using var bench = new DeviceBench(Path.Combine(root, name), true, true,
                timeoutMs: fault == SourceFault.Late ? 150 : 2000, source: driver);
            await bench.ConnectAsync();
            bench.Instrument.Fault = fault;
            var run = bench.Host.Submit("A", "fault", bench.Registry.Compile(definition));
            if (fault == SourceFault.Hold)
            {
                await bench.Instrument.Measuring.Task.WaitAsync(TimeSpan.FromSeconds(5));
                run.Cancel();
                bench.Instrument.Continue.TrySetResult();
            }
            var result = await run.Completion.WaitAsync(TimeSpan.FromSeconds(15));
            if (result.State == TestRunState.Completed || !bench.Host.Resources.Snapshot().Any(r => r.Quarantined) ||
                bench.Instrument.EnableCount != (name is "wrong-setting" or "skipped" ? 0 : 1) || fault == SourceFault.None && bench.Instrument.Enabled)
                throw new Exception(name + " · expected quarantine/no retry and independent cleanup on healthy wire: " +
                    result.State + " / " + result.Verdict + " / enabled " + bench.Instrument.Enabled + " / " + string.Join(" ", result.Errors));
            if (fault == SourceFault.Late)
            {
                await Task.Delay(550);
                try { await bench.Host.Devices.RecoverAsync(bench.DeviceId); throw new Exception("Late reply cleared quarantine."); }
                catch (Exception error) when (error is IOException or InvalidOperationException or AggregateException) { }
                if (!bench.Host.Resources.Snapshot().Any(r => r.Quarantined)) throw new Exception("Lost quarantine.");
                await bench.Host.Devices.DisconnectAsync(bench.DeviceId);
                bench.Instrument.Fault = SourceFault.None;
                try { await bench.Host.Devices.ConnectAsync(bench.DeviceId); throw new Exception("Enabled device re-admitted."); }
                catch (InvalidOperationException) { }
                if (!bench.Host.Resources.Snapshot().Any(r => r.Quarantined)) throw new Exception("Reopen cleared quarantine.");
                bench.Instrument.Enabled = false; // Independent simulator intervention, never an automatic retry.
                await bench.Host.Devices.RecoverAsync(bench.DeviceId);
                if (bench.Host.Resources.Snapshot().Any(r => r.Quarantined)) throw new Exception("Independent recovery failed.");
            }
            Console.WriteLine(name + " · quarantined · no replay");
        }
    }
}
