using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Ate;
using Ate.Controls;
using Ate.Instruments;
using Ate.Instruments.Zus;
using Ate.Simulation;
using Ate.Views;
using SimpleSharp.Communication;
using SimpleSharp.Communication.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.TestEngine;

internal static class ZusScopeChecks
{
    internal static void Run(string root, string output, string[] args)
    {
        Directory.CreateDirectory(root);
        var instrument = new Fixture();
        var server = instrument.Listen();
        try
        {
            var scope = new ZusScope("127.0.0.1", server.Port, 1500);
            Protocol(root, scope, instrument).GetAwaiter().GetResult();
            int replay = Array.IndexOf(args, "--replay");
            if (replay >= 0)
            {
                instrument.Ch3 = File.ReadAllBytes(args[replay + 1]);
                instrument.Ch4 = File.ReadAllBytes(args[replay + 2]);
            }
            Desktop(root, output, args, scope, instrument);
            Check(instrument.Queries.All(query => query.Contains('?') && !query.Contains(';')), "Unexpected write");
            Console.WriteLine("ZUS · protocol, WFM, engine channel mapping, offscreen acquisition, replay and export passed.");
        }
        finally { server.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    // Ten kilohertz at 1 MSa/s. Nonzero offset and probe ratio catch double calibration.
    private static byte[] Record(int type, int high = 15)
    {
        int width = type switch { 0 or 1 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, _ => 8 };
        const int count = 2000;
        byte[] bytes = new byte[392 + count * width];
        "WFM\0ZUS6104"u8.CopyTo(bytes);
        "V"u8.CopyTo(bytes.AsSpan(328));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(240), type);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(312), count);
        void Field(int p, double v) => BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(p), v);
        Field(248, .0002); Field(264, 1); Field(272, .5); Field(280, .001); Field(288, .003);
        Field(296, 1_000_000); Field(304, .002); Field(320, 10);
        for (int i = 0; i < count; ++i)
        {
            int level = i % 100 < high ? 1 : 0;
            var sample = bytes.AsSpan(392 + i * width);
            switch (type)
            {
                case 0: case 1: sample[0] = level == 1 ? (byte)240 : (byte)0; break;
                case 2: case 3: BinaryPrimitives.WriteInt16LittleEndian(sample, (short)(2048 + 400 * level)); break;
                case 4: case 5: BinaryPrimitives.WriteInt32LittleEndian(sample, 2048 + 400 * level); break;
                case 6: BinaryPrimitives.WriteSingleLittleEndian(sample, level - .5f); break;
                case 7: BinaryPrimitives.WriteDoubleLittleEndian(sample, level - .5); break;
            }
        }
        return bytes;
    }

    private static async Task Reject<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static async Task Protocol(string root, ZusScope scope, Fixture fixture)
    {
        Check(ScopeCommands.Rate(5e8) == "500 MSa/s" && ScopeCommands.Rate(1e9) == "1 GSa/s" &&
            ScopeCommands.Rate(999.99999) == "1 kSa/s" && ScopeCommands.Frequency(new(10000, 50)) == "10 kHz" &&
            EngineeringText.Format(-.0000045, "V") == "-4.5 µV" && EngineeringText.Format(2e-9, "s") == "2 ns" &&
            EngineeringText.Format(1.2e-17, "V") == "12 aV" && EngineeringText.Limits(9900, 10100, "Hz") == "[9.9, 10.1] kHz" &&
            EngineeringText.Format(.0002, "s/div") == "200 µs/div" && EngineeringText.Format(0.05, "V/div") == "50 mV/div" &&
            EngineeringText.Format(0, "V") == "0 V" && EngineeringText.Format(-0d, "V") == "0 V" &&
            EngineeringText.Format(null, "Hz") == "—" && EngineeringText.Format(.01, "mV") == "10 µV" &&
            EngineeringText.Format(0.15, "%") == "0.15 %" && EngineeringText.Format(1500, "count") == "1500 count" &&
            OutputText.Quantity(.005, "V", 4) == "0.0050 V" && OutputText.Quantity(.005, "V", null) == "5 mV",
            "SI values, units, rounding and explicit precision");
        var race = new CommunicationException(CommunicationError.Timeout, "wait",
            new CommunicationException(CommunicationError.ResourceLimit, "block length"));
        Check(ScopeCommands.Error(race).Contains("接收上限"), "Quota takes precedence over session shutdown timeout");
        var status = await scope.ProbeAsync();
        var refused = new AggregateException(new CommunicationException(CommunicationError.OpenFailed, "open",
            new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused)));
        Check(ScopeCommands.Error(refused).Contains("连接被拒绝"), "TCP connection guidance");
        Check(status.RunMode == "STOP" && status.Trigger == "AUTO" && status.Depth == 2000 &&
            status.Channels[2] == new ZusChannel(3, true, "DC", 1, .5) && !status.Channels[0].Enabled, "Probe");
        var pair = await scope.CapturePairAsync(3, 4, ZusSource.Memory);
        var wave = pair.Second.Waveform;
        Check(pair.StoppedGridAligned && ScopeCommands.Timing(pair.First.Waveform)?.DutyCyclePercent == 50 &&
            ScopeCommands.Timing(wave) is { FrequencyHz: 10000, DutyCyclePercent: 15 } && wave.Statistics.PeakToPeak == 1 &&
            wave.Samples.Span[15] == -.5 && wave.ProbeFactor == 10 && wave.FirstSeconds == -.001, "Dual record");
        string wfm = Path.Combine(root, "test.wfm"), csv = Path.Combine(root, "test.csv");
        await wave.SaveAsync(wfm);
        await wave.ExportCsvAsync(csv);
        Check(File.ReadAllBytes(wfm).SequenceEqual(fixture.Ch4) && File.ReadLines(csv).Count() == 2001 &&
            File.ReadLines(csv).Take(2).SequenceEqual(["time_s,voltage_V", "-0.001,0.5"]), "Raw and CSV");
        await Reject<IOException>(() => pair.First.Waveform.SaveAsync(wfm));
        Check(File.ReadAllBytes(wfm).SequenceEqual(fixture.Ch4) && !Directory.EnumerateFiles(root, "*.tmp").Any(), "No overwrite");
        for (int type = 0; type < 8; ++type)
        {
            File.WriteAllBytes(wfm, Record(type));
            var samples = (await ZusWaveform.OpenAsync(wfm)).Samples;
            double value = type switch { 0 => (240 - 2048) / 400d - .5, 1 => (-16 - 2048) / 400d - .5, _ => .5 };
            Check(Math.Abs(samples.Span[0] - value) < 1e-12, "WFM sample type " + type);
        }
        File.WriteAllBytes(wfm, Record(2, 0));
        Check(ScopeCommands.Timing(await ZusWaveform.OpenAsync(wfm)) == null, "DC timing");
        var corrupt = Record(7);
        BinaryPrimitives.WriteDoubleLittleEndian(corrupt.AsSpan(392), double.NaN);
        foreach (var invalid in new[] { corrupt, fixture.Ch3[..^1], new byte[392], Record(8) })
        {
            File.WriteAllBytes(wfm, invalid);
            await Reject<InvalidDataException>(() => ZusWaveform.OpenAsync(wfm));
        }

        fixture.Queries.Clear();
        fixture.Model = "other";
        await Reject<InvalidDataException>(() => scope.ProbeAsync());
        Check(fixture.Queries.SequenceEqual(["*IDN?"]), "Unknown model");
        fixture.Model = "ZUS6104";
        fixture.Echo = "1";
        await Reject<InvalidDataException>(() => scope.CaptureAsync(3));
        fixture.Echo = "0";
        fixture.Mode = "RUN";
        await Reject<InvalidDataException>(() => scope.CaptureAsync(3, ZusSource.Memory));
        await Reject<InvalidDataException>(() => scope.CaptureAsync(1));
        Check(!fixture.Queries.Any(q => q.StartsWith(":WAVE")), "Refuse before reading");
        fixture.Override = "#0"u8.ToArray();
        await Reject<InvalidDataException>(() => scope.CaptureAsync(3));
        foreach (var header in new[] { "#A0999999999", "#9134217729" })
        {
            fixture.Override = Encoding.ASCII.GetBytes(header);
            try { await scope.CaptureAsync(3); throw new Exception("Oversized SCPI block accepted"); }
            catch (CommunicationException error)
            {
                Check(ScopeCommands.Error(error).Contains("接收上限"),
                    $"Lost SCPI length error for {header}: {error} {error.Data["SessionRetirement"]}");
            }
        }
        fixture.Override = null;
        await Engine(root, scope, fixture);

        fixture.Queries.Clear();
        await Reject<InvalidDataException>(() => scope.CaptureAsync(4, ZusSource.Memory));
        Check((await scope.ProbeAsync()).RunMode == "未知" && !(await scope.CapturePairAsync(3, 4)).StoppedGridAligned &&
            !fixture.Queries.Any(q => q is ":RUNmode?" or ":TRIGger:STATE?" or ":SCPI:ECHO?"), "Compatibility queries");
    }

    private sealed class ReadStep : ITestEngineExtension, ITestStep
    {
        public TestExtensionId Identity => new("zus-check", 1);
        public void Register(TestExtensionBuilder builder) =>
            builder.RegisterStep(new("scope.read", 1, [], Oscilloscope.Contract.Methods.Single().Outputs, () => this)
            {
                RequiredDeviceInterfaces = new Dictionary<string, TestContractId> { ["scope"] = Oscilloscope.Contract.Identity }
            });

        public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token) =>
            new(await context.DeviceAsync("scope", "capture", new Dictionary<string, TestValue>
            {
                ["channel"] = TestValue.String("CH1"), ["coupling"] = TestValue.String("DC"),
                ["timebase"] = TestValue.Record(new Dictionary<string, TestValue>
                {
                    ["count"] = TestValue.Numeric(8, "count"), ["interval"] = TestValue.Numeric(10, "us")
                })
            }, token));
    }

    private static async Task Engine(string root, ZusScope scope, Fixture fixture)
    {
        var registry = TestRegistry.Create(Oscilloscope.Extension, new ZusScopeProvider(_ => scope, 3, 4), new ReadStep());
        await using var data = new TestDataStore(Path.Combine(root, "engine"));
        await using var host = new TestEngineHost(registry, data);
        host.Devices.Add(new("unit", ZusScopeProvider.ProviderId, 1, new Dictionary<string, TestValue>()));
        await host.Devices.ConnectAsync("unit");
        host.ConfigureStation(new("A", [new("scope", "unit")]));
        var plan = registry.Compile(new TestPlanDefinition { Id = "scope", Main = new() { Id = "sample", TypeId = "scope.read" } });
        fixture.Queries.Clear();
        var result = await host.Submit("A", "unit-test", plan).Completion;
        Check(result.State == TestRunState.Completed && result.Steps.Single().Outputs["samples"].Items
            .Select(n => n.Number).SequenceEqual([.5, .5, .5, .5, .5, -.5, -.5, -.5]) &&
            fixture.Queries.Contains(":WAVE:READ? CHANnel3,SCREEN"), "Mapped CH3 " + string.Join(" ", result.Errors));
        fixture.Queries.Clear();
        fixture.Coupling = "AC";
        var mismatch = await host.Submit("A", "mismatch", plan).Completion;
        Check(mismatch.State != TestRunState.Completed && !fixture.Queries.Any(q => q.StartsWith(":WAVE")), "Coupling mismatch");
        fixture.Coupling = "DC";
        fixture.Model = "ZUS8000-adapter";
        host.Devices.Add(new("adapter", ZusScopeProvider.ProviderId, 1, new Dictionary<string, TestValue>()));
        await Reject<InvalidDataException>(() => host.Devices.ConnectAsync("adapter"));
    }

    private static void Desktop(string root, string output, string[] args, ZusScope scope, Fixture fixture)
    {
        bool compact = args.Contains("--compact");
        string wfm = Path.Combine(root, "selected.wfm"), csv = Path.Combine(root, "selected.csv");
        ScopeWorkspace view = null!;
        using var ui = TestSession.Start("示波器采集", () =>
        {
            view = new(Application.Current!.Dispatcher, op => op == ScopeFile.Csv ? csv : wfm);
            return StudioUi.ToolWindow("scope", "示波器采集  ·  ZUS", view, "仅读取").Root;
        }, compact ? 800 : 1180, compact ? 480 : 720, BackendKind.Offscreen,
            initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        string Read(string name = "ScopeStatus") => ui.State(Locator.ByName(name)).Text;
        void Enter(string name, string value)
        {
            ui.Focus(Locator.ByName(name));
            ui.PressKey(Key.A, KeyModifiers.Ctrl);
            ui.CommitText(value);
            ui.WaitForIdle();
        }
        // The offscreen clock advances independently of network IO and file writes.
        void WaitFor(Func<bool> ready, string what, int seconds = 3)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(seconds)) ui.Pump(5);
            if (!ready()) throw new TimeoutException(what + " " + Read());
        }
        void Click(string name)
        {
            ui.WaitForIdle();
            ui.Click(Locator.ByName(name));
            WaitFor(() => !view.Busy, name, name == "CancelScope" ? 3 : 15);
            ui.WaitForIdle();
        }
        ui.WaitForIdle();
        Enter("HostField", scope.Host);
        Enter("PortField", scope.Port.ToString());
        Click("CheckScope");
        Check(Read().Contains(fixture.Model), Read());
        ui.Focus(Locator.ByName("ScopeChannel"));
        for (int i = 0; i < 5; ++i) ui.PressKey(Key.Down);
        Click("AcquireScope");
        Check(Read().Contains("分路查询") && Read("FirstTraceKey").Contains("CH3") && Read("SecondTraceKey").Contains("CH4"), Read());
        ui.Focus(Locator.ByName("ActiveTrace"));
        ui.PressKey(Key.Down);
        ui.WaitForIdle();
        Click("FitTrace");
        if (args.Contains("--capture"))
        {
            using var file = File.Create(Path.Combine(output, compact ? "zus-scope-compact.png" : "zus-scope.png"));
            var size = ui.Window.PixelSize;
            PngImage.Write(file, (int)size.Width, (int)size.Height, ui.Screenshot());
        }
        Click("ExportWfm");
        Check(File.Exists(wfm) && File.ReadAllBytes(wfm).SequenceEqual(fixture.Ch4), "CH4 save " + Read());
        var selected = ZusWaveform.OpenAsync(wfm).GetAwaiter().GetResult();
        var timing = ScopeCommands.Timing(selected);
        Check(Read("ScopeSamples").EndsWith(ScopeCommands.Rate(selected.SampleRateHz)) &&
            Read("ScopeFrequency") == ScopeCommands.Frequency(timing) &&
            Read("ScopeMean") == EngineeringText.Format(selected.Statistics.Mean, selected.Unit), "Scope SI readouts");
        var duty = ScopeCommands.Duty(timing);
        Check(Read("ScopeDuty") == duty, "CH4 metrics");
        fixture.Override = "#0"u8.ToArray();
        Click("AcquireScope");
        Check(Read().Contains("#0") && Read().Contains("仍显示") && Read("ScopeDuty") == duty, Read());
        Click("OpenWfm");
        Check(Read("ScopeHeading").Contains("selected.wfm"), Read());
        Click("ExportScopeCsv");
        Check(File.Exists(csv) && File.ReadLines(csv).Count() == selected.Samples.Length + 1, Read());
        void BeginWaitingForTrigger()
        {
            fixture.Queries.Clear();
            fixture.Override = [];
            ui.Click(Locator.ByName("AcquireScope"));
            WaitFor(() => fixture.Queries.Contains(":WAVE:READ? CHANnel3,SCREEN"), "Waiting for trigger");
            Check(view.Busy, "Acquisition must not block the UI");
        }
        BeginWaitingForTrigger();
        Click("CancelScope");
        Check(Read().Contains("已取消"), Read());
        BeginWaitingForTrigger();
        bool closed = false;
        view.CloseWhenIdle(() => closed = true);
        WaitFor(() => closed && !view.Busy, "Close while waiting for trigger");
    }

    private sealed class Fixture
    {
        internal byte[] Ch3 = Record(2, 50), Ch4 = Record(7);
        internal string Model = "ZUS5054Pro", Mode = "STOP", Echo = "0", Coupling = "DC";
        internal byte[]? Override;
        internal readonly ConcurrentQueue<string> Queries = new();

        internal LoopbackServer Listen() => new ByteSimulator(SimulatedRequests.Terminated(), (bytes, _) =>
        {
            Check(bytes[^1] == 10 && !bytes.Contains((byte)13), "SCPI line ending");
            string query = Encoding.ASCII.GetString(bytes, 0, bytes.Length - 1);
            Queries.Enqueue(query);
            if (query.StartsWith(":WAVE:READ? "))
            {
                byte[] wave = query switch
                {
                    ":WAVE:READ? CHANnel3,SCREEN" or ":WAVE:READ? CHANnel3,MEMORY" => Ch3,
                    ":WAVE:READ? CHANnel4,SCREEN" or ":WAVE:READ? CHANnel4,MEMORY" => Ch4,
                    _ => throw new Exception(query)
                };
                string header = wave == Ch3 ? $"#A{wave.Length:D10}" : $"#{wave.Length.ToString().Length}{wave.Length}";
                byte[] data = Override ?? [.. Encoding.ASCII.GetBytes(header), .. wave, 13, 10];
                return ValueTask.FromResult(new SimulatedReply(data, PrefixBytes: Math.Min(12, data.Length), SegmentBytes: 4093));
            }
            string response = query switch
            {
                "*IDN?" => $"Test instruments,{Model},fixture,1.0,revision",
                ":SCPI:ECHO?" => Echo,
                ":RUNmode?" => Mode,
                ":TRIGger:STATE?" => "AUTO",
                ":ACQuire:SRATe?" => "1E6",
                ":ACQuire:DEPTh?" => "2000",
                ":TIMebase:SCALe?" => "2.0E-4",
                ":CHANnel1:DISPlay?" or ":CHANnel2:DISPlay?" => "0",
                ":CHANnel3:DISPlay?" or ":CHANnel4:DISPlay?" => "1",
                ":CHANnel3:COUPling?" or ":CHANnel4:COUPling?" => Coupling,
                ":CHANnel3:SCALe?" or ":CHANnel4:SCALe?" => "1",
                ":CHANnel3:OFFSet?" or ":CHANnel4:OFFSet?" => "0.5",
                _ => throw new Exception(query)
            };
            return ValueTask.FromResult(new SimulatedReply(Encoding.ASCII.GetBytes(response + "\n")));
        }, maximumReplyBytes: 16 * 1024 * 1024).Listen(parallelConnections: 2);
    }
}
