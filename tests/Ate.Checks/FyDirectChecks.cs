using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Ate;
using Ate.Instruments.Fy3900;
using Ate.Bench.Fy3900Direct;
using Ate.Instruments.Zus;
using Ate.Simulation;
using Ate.Visual;
using Ate.Views;
using SimpleSharp.Communication.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.TestEngine.Communication;

internal static class FyDirectChecks
{
    internal static void Run(string root, string output, string[] args)
    {
        Directory.CreateDirectory(root);
        if (args is ["--fy-direct", "--open", var file, ..]) { Open(file, root, output, args.Contains("--selection")); return; }
        Exercise(root).GetAwaiter().GetResult();
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
    }

    internal sealed class Generator
    {
        internal readonly Dictionary<string, string> Fields = new()
        {
            ["MN"]="255", ["FN"]="255", ["MW"]="0", ["FW"]="1", ["MD"]="50000", ["FD"]="15000",
            ["MF"]="00010000.000000", ["FF"]="00010000.000000", ["MA"]="50000", ["FA"]="50000",
            ["MO"]="0", ["FO"]="0", ["MP"]="0", ["FP"]="0"
        };
        internal int Writes;
        internal bool Synced, RejectAmplitude, Unsafe, SwapInputs;
        internal int Pairs, StaleAt = 2;
        internal string? Recorded;
        private byte[]? _initialCh3;
        internal CommunicationServiceProfile Profile()
        {
            var port = new ByteSimulator(SimulatedRequests.EachWrite(), (bytes, _) =>
            {
                string command = Encoding.ASCII.GetString(bytes).TrimEnd('\n');
                string response;
                if (command == "UMO") response = "FY3900-30M\n\n\n\n";
                else if (command.StartsWith("RSA")) response = Synced ? "255\n\n" : "0\n\n";
                else if (command.StartsWith('R')) response = Fields[command[1..]] + "\n\n";
                else
                {
                    string key = command[1..3], value = command[3..];
                    Writes++;
                    if (command[0] != 'W' || key[1] != 'N' && (Fields["MN"] != "0" || Fields["FN"] != "0"))
                        Unsafe = true;
                    if (!RejectAmplitude || key != "FA")
                        Fields[key] = key[1] switch
                        {
                            'W' when value is "0" or "1" => value,
                            'A' => (decimal.Parse(value, CultureInfo.InvariantCulture) * 10000).ToString("0", CultureInfo.InvariantCulture),
                            'F' when value.Length == 15 && value[8] == '.' => value,
                            'N' when value is "1" or "0" => value == "1" ? "255" : "0",
                            _ => throw new InvalidDataException(command)
                        };
                    response = "\n\n";
                }
                return ValueTask.FromResult(new SimulatedReply(Encoding.ASCII.GetBytes(response), SegmentBytes:1));
            });
            return CommunicationServiceProfile.VirtualUart("gen", "fy-direct", () => port.CreateStream(1), false, 500);
        }

        private byte[] Screen(string prefix)
        {
            if (SwapInputs) prefix = prefix == "M" ? "F" : "M";
            // The first read after the first change still contains the previous screen.
            if (prefix == "M" && !SwapInputs && ++Pairs == StaleAt) return _initialCh3!;
            Check(Fields[prefix+"N"] == "255", "Sampling a disabled generator");
            double hz = double.Parse(Fields[prefix+"F"], CultureInfo.InvariantCulture);
            if (Recorded != null)
            {
                int index = hz switch
                {
                    10000 => 0, 5000 or 8000 => 1, 12000 or 16000 => 2, 20000 or 6000 => 3,
                    _ => throw new InvalidOperationException("No matching recording for this setting.")
                };
                int channel = prefix == "M" ? 3 : 4;
                var raw = File.ReadAllBytes(Path.Combine(Recorded,$"g{index}ch{channel}.wfm"));
                Check(raw.Length == 2000392,"Expected one million 16-bit samples");
                return [.. "#72000392"u8, .. raw];
            }
            double amplitude = double.Parse(Fields[prefix+"A"]) / 20000;
            double duty = double.Parse(Fields[prefix+"D"]) / 100000;
            const int count = 10000;
            byte[] bytes = new byte[392 + 4*count];
            "WFM\0Loopback"u8.CopyTo(bytes);
            bytes[328] = (byte)'V';
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(240), 6);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(312), count);
            void Field(int offset, double value) => BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(offset), value);
            Field(248,.0002); Field(264,1); Field(288,.002); Field(296,5e6); Field(320,1);
            for (int i = 0; i < count; i++)
            {
                double t = i * hz / 5e6;
                double v = Fields[prefix+"W"] == "0" ? Math.Sin(t*Math.Tau) : t%1 < duty ? 1 : -1;
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(392+4*i), (float)(v * amplitude));
            }
            byte[] block = [.. "#540392"u8, .. bytes];
            if (prefix == "M") _initialCh3 ??= block;
            return block;
        }

        internal LoopbackServer Scope()
        {
            var osc = new ByteSimulator(SimulatedRequests.Terminated(), (bytes, _) =>
            {
                string query = Encoding.ASCII.GetString(bytes).TrimEnd('\n');
                byte[] reply = query switch
                {
                    "*IDN?" => "Test,ZUS8000-adapter,fixture,1\n"u8.ToArray(),
                    ":ACQuire:SRATe?" => Encoding.ASCII.GetBytes(Recorded == null ? "5000000\n" : "500000000\n"),
                    ":ACQuire:DEPTh?" => Encoding.ASCII.GetBytes(Recorded == null ? "10000\n" : "1000000\n"),
                    ":TIMebase:SCALe?" => "0.0002\n"u8.ToArray(),
                    ":CHANnel1:DISPlay?" or ":CHANnel2:DISPlay?" => "0\n"u8.ToArray(),
                    ":CHANnel3:DISPlay?" or ":CHANnel4:DISPlay?" or
                    ":CHANnel3:SCALe?" or ":CHANnel4:SCALe?" => "1\n"u8.ToArray(),
                    ":CHANnel3:COUPling?" or ":CHANnel4:COUPling?" => "DC\n"u8.ToArray(),
                    ":CHANnel3:OFFSet?" or ":CHANnel4:OFFSet?" => "0\n"u8.ToArray(),
                    ":WAVE:READ? CHANnel3,SCREEN" => Screen("M"),
                    ":WAVE:READ? CHANnel4,SCREEN" => Screen("F"),
                    _ => throw new InvalidDataException(query)
                };
                return ValueTask.FromResult(new SimulatedReply(reply, SegmentBytes: Recorded == null ? 1024 : 16384));
            }, maximumReplyBytes: 2 * 1024 * 1024);
            return osc.Listen();
        }
    }

    private static async Task Exercise(string root)
    {
        var plan = DirectPlan.Default();
        var gen = new Generator();
        var profile = gen.Profile();
        var initial = await Fy3900Sweep.InspectAsync(profile, default);
        foreach (var bad in new[] { new SignalSetting(Shape.Sine, 4999, 2), new(Shape.Rectangle, 20001, 3),
            new(Shape.Rectangle, 6000, 5.001m), new(Shape.Sine, 6000, 1.999m), new((Shape)2, 6000, 5),
            new(Shape.Sine, 6000, 2.0001m), new(Shape.Sine, 9999, 2), new(Shape.Sine, 8000, 2) })
        {
            try
            {
                (plan with { Groups = [plan.Groups[0] with { Afg1 = bad }] }).Bind(initial);
                throw new Exception("Unsafe or ambiguous output accepted");
            }
            catch (InvalidDataException) { }
        }
        gen.Synced = true;
        try
        {
            await Fy3900Sweep.RunAsync(profile, initial, plan.Groups, (_,_,_)=>Task.CompletedTask, default);
            throw new Exception("Channel sync accepted");
        }
        catch (InvalidDataException) { Check(gen.Writes == 0, "Modified synchronized outputs"); }
        gen.Synced = false;
        await using var scope = gen.Scope();
        gen.SwapInputs = true;
        var wrong = Directory.CreateDirectory(Path.Combine(root,"swapped")).FullName;
        try
        {
            await plan.AcquireAsync(profile, new("127.0.0.1",scope.Port), wrong, default);
            throw new Exception("Swapped scope leads accepted");
        }
        catch (InvalidDataException e)
        {
            Check(gen.Writes == 0 && e.Message.Contains("初始测量不符"), "Wrote before checking the leads");
        }
        gen.SwapInputs = false;
        var replay = await plan.AcquireAsync(profile, new("127.0.0.1",scope.Port), root, default);
        Check(!gen.Unsafe && gen.Pairs == plan.Groups.Length+2 && gen.Writes == (plan.Groups.Length+1)*10 &&
            initial == await Fy3900Sweep.InspectAsync(profile, default), "Unsafe transition or failed restoration");
        Check(replay.Results.Count == 8 && await replay.EvaluateAsync(default), "Full replay");
        Check(replay.Results[0].PlateauDifferenceV == null && replay.Results[1].PlateauDifferenceV == 5,
            "Rectangle diagnostic must not replace the Vpp of a sine");
        var fail = new DirectReplay(plan, Directory.CreateDirectory(Path.Combine(root,"fail")).FullName);
        await fail.AddAsync(0, initial.Settings, await ZusWaveform.OpenAsync(Path.Combine(wrong,"g0ch3.wfm")),
            await ZusWaveform.OpenAsync(Path.Combine(wrong,"g0ch4.wfm")), default);
        Check(fail.Results.All(r => r.Failed.Contains("正占空比")) && !await fail.EvaluateAsync(default),
            "Offline replay must preserve failed checks on both channels");
        var project = VisualProject.Read(Path.Combine(root,"FY3900_Direct.atevis"));
        Check(project.Schema == 10 && project.Blocks.Count(b => b.Kind == BlockKind.Check) == 40, "Timing blocks");
        string package = File.ReadAllText(Directory.GetFiles(root, "*.atepkg").Single());
        Check(package.Contains("ATE.NET/Visual/10") && package.Contains("\"MinimumRunner\":10"), "Timing reader contract");
        try
        {
            RunPackage.FromSnapshot(Encoding.UTF8.GetBytes(package.Replace("\"MinimumRunner\":10", "\"MinimumRunner\":9")));
            throw new Exception("Downgraded run package accepted");
        }
        catch (InvalidDataException) { }
        foreach (bool reject in new[] { true, false })
        {
            var broken = new Generator { RejectAmplitude = reject };
            using var stop = new CancellationTokenSource();
            try
            {
                await Fy3900Sweep.RunAsync(broken.Profile(), initial, plan.Groups, (_, _, _) =>
                {
                    if (reject) throw new Exception("Generator ignored a setting but measurement proceeded");
                    stop.Cancel();
                    return Task.CompletedTask;
                }, stop.Token);
                throw new Exception("Fault treated as success");
            }
            catch (IOException e)
            {
                Check(broken.Fields["MN"] == "0" && broken.Fields["FN"] == "0" && !broken.Unsafe &&
                    e.Message.Contains("回读确认") && (!reject || e.Message.Contains("WFA")), e.Message);
            }
        }
        Console.WriteLine("Direct · bounds, no writes on failed preflight, stale screen retry, restoration, failed replay, mismatch and cancellation passed.");
    }

    private static void Open(string file, string root, string output, bool selection)
    {
        VisualDesk desk = null!;
        using var ui = TestSession.Start("双通道直连", () =>
        {
            desk = new(root, Application.Current!.Dispatcher);
            return desk.Shell.Root;
        }, 1440, 870, BackendKind.Offscreen, initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        desk.AttachWindow(ui.Window);
        if (selection)
        {
            string copy = Path.Combine(root, "preview.atevis");
            File.Copy(file, copy);
            file = copy;
        }
        desk.OpenInitialProject(Path.GetFullPath(file));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (desk.Project.Name != "FY3900_Direct" && timer.Elapsed.TotalSeconds < 20) ui.Pump(5);
        ui.WaitForIdle();
        Check(desk.Project.Name == "FY3900_Direct", "Could not open the measured replay");
        if (selection)
        {
            if (desk.Project.Program == null)
            {
                var program = TestProgram.Import(desk.Project).Apply(desk.Project);
                desk.Edit(program, program.Blocks[0].Id);
                ui.WaitForIdle();
            }
            var tabs = desk.Shell.Find<ScrollViewer>("Tabs");
            StudioNavigation.Reveal(ui, desk, "测试序列");
            var bricks = ((Panel)tabs.Content!).Children.OfType<Button>().Single(b => b.Text == "测试序列");
            tabs.BringIntoView(bricks);
            ui.WaitForIdle();
            ui.ClickAt(bricks.WindowBounds.X + 20, bricks.WindowBounds.Y + 10);
            ui.WaitForIdle();
            var board = desk.Shell.Find<ScrollViewer>("Board");
            var tree = (TreeDataGrid<string>)board.Content!;
            Check(desk.Page == "测试序列", "Execution preview did not open");
            foreach (int start in new[] { 0, 24, 52 })
            {
                tree.VerticalOffset = start * tree.ItemHeight;
                ui.WaitForIdle();
                var offset = tree.VerticalOffset;
                var anchor = tree.GetRealizedItem(start + 1)!;
                var area = anchor.WindowBounds;
                var frame = ui.Screenshot();
                int stride = (int)ui.Window.PixelSize.Width * 4;
                foreach (int index in new[] { 6, 7, 8, 5, 4, 6 })
                {
                    var row = tree.GetRealizedItem(start + index)!;
                    ui.ClickAt(row.WindowBounds.X + 135, row.WindowBounds.Y + 15);
                    ui.WaitForIdle();
                    Check(board.Content == tree && tree.VerticalOffset == offset && anchor == tree.GetRealizedItem(start+1) &&
                        desk.Selected == desk.Project.Blocks[start + index].Id, $"Execution preview replaced at {start+index}");
                    var next = ui.Screenshot();
                    for (int y = (int)area.Y + 2; y < (int)area.Bottom - 2; y++)
                    {
                        int at = y * stride + (int)area.X * 4;
                        int length = ((int)area.Width - 20) * 4;
                        Check(frame.AsSpan(at, length).SequenceEqual(next.AsSpan(at, length)), "Unrelated row changed on selection");
                    }
                }
            }
            Console.WriteLine("Blocks · 18 changes, same tree, stable scroll position and unchanged reference row pixels");
            return;
        }
        using var image = File.Create(Path.Combine(output,"fy-direct.png"));
        var size = ui.Window.PixelSize;
        PngImage.Write(image,(int)size.Width,(int)size.Height,ui.Screenshot());
        Console.WriteLine($"Studio · {desk.Project.Tables!.Single().Records.Length} records and {desk.Project.Blocks.Length} blocks");
    }
}
