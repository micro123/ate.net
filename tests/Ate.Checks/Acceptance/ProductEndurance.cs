using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using static VirtualProduct;

// Resource samples are taken from the installed Runner, not the test harness or its short-lived workers.
internal static class ProductEndurance
{
    private const long MiB = 1024 * 1024;
    private sealed record Sample(long Private, int Handles);
    private static readonly (int Version, string Kind)[] Sequence =
    [
        (1,"mixed"), (1,"normal"), (2,"limits"), (3,"normal"),
        (2,"cancel"), (2,"normal"), (3,"mixed"), (3,"normal")
    ];

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        Ensure(sorted.Length == 32, "resource window");
        return (sorted[15] + sorted[16]) / 2;
    }

    internal static void Run(ProductRun line, string output, string[] args)
    {
        string option = args.Single(s => s.StartsWith("--soak-hours=") || s.StartsWith("--stress="));
        bool paced = option.StartsWith("--soak-hours=");
        int number = int.Parse(option.Split('=')[1], CultureInfo.InvariantCulture);
        if (paced ? number is < 8 or > 24 : number < 96 || number % 32 != 0)
            throw new ArgumentException("Use --soak-hours=8..24 or --stress=N (N >= 96, multiple of 32)");
        int target = paced ? number * 250 : number;
        TimeSpan duration = paced ? TimeSpan.FromHours(number) : TimeSpan.Zero;
        string mode = paced ? "soak" : "stress";
        string log = Path.Combine(output, "products-" + mode + ".jsonl");
        using var writer = new StreamWriter(new FileStream(log, FileMode.Create, FileAccess.Write, FileShare.Read))
            { AutoFlush = true };
        void Note(object value) => writer.WriteLine(JsonSerializer.Serialize(value));
        string install = Path.GetDirectoryName(line.Runner)!;
        string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(install,file))));
        var volume = new DriveInfo(Path.GetPathRoot(line.Storage)!);
        Ensure(volume.AvailableFreeSpace > (paced ? 20_480 : 1024)*MiB, "free disk space");
        var usage = new List<Sample>();
        var wall = new Stopwatch();
        var startUtc = DateTimeOffset.UtcNow;
        try
        {
            using (var client = line.Start())
            {
                int pid = client.Process.Id;
                var cold = client.Request("status");
                Ensure(!cold.Running && !cold.Loaded, "unclean session");
                var runtime = client.Process.Modules.Cast<ProcessModule>().Single(p => p.ModuleName == "coreclr.dll");
                var runtimeVersion = Path.GetFileName(Path.GetDirectoryName(runtime.FileName));
                Note(new { mode, number, target, pid, startUtc, runtimeVersion, coreclr = runtime.FileVersionInfo.ProductVersion,
                    jit = Hash("Jint.dll"), gui = Hash("SimpleSharp.Gui.dll"), native = Hash("simple_sharp_native.dll"), framework = Hash("SimpleSharp.TestEngine.dll"),
                    engine = Hash("Ate.Engine.dll"), runner = Hash("Ate.Runner.dll"), archive = Hash("ate-release.json"),
                    versions = All.SelectMany(p => Enumerable.Range(1,3).Select(v => new { p.Name, Version=v,
                        line.Get(p,v).Release.Digest, line.Get(p,v).Package.PackageId })) });
                Console.WriteLine($"Starting {mode} PID {pid}, {startUtc:O}, .NET {runtimeVersion}, target {target} batches / {duration}.");
                wall.Start();
                int cycle = 0;
                long previous = Stopwatch.GetTimestamp();
                while (line.Batches < target || wall.Elapsed < duration)
                {
                    foreach (var p in All)
                    foreach (var (version,kind) in Sequence)
                    {
                        // Pace simulated scans at 12 s per batch on average. Replacements after an error
                        // or cancellation start immediately; compensate at the next scheduled scan.
                        int i = line.Batches;
                        bool recovery = i % 8 is 1 or 5 or 7;
                        var wait = TimeSpan.FromSeconds(i * 12d) - wall.Elapsed;
                        if (paced && !recovery && wait > TimeSpan.Zero) Thread.Sleep(wait);
                        Ensure(Stopwatch.GetElapsedTime(previous).TotalSeconds <= 60, "unplanned gap between scans");
                        previous = Stopwatch.GetTimestamp();
                        Ensure(volume.AvailableFreeSpace >= 1024*MiB, "low storage");
                        var ids = ProductRun.Serials(p, $"{mode.ToUpperInvariant()}{i+1:D6}", kind, (cycle + i/2) % 4);
                        var image = line.Get(p, version);
                        Guid key = line.Batch(client, image, ids, kind);
                        client.Process.Refresh();
                        Ensure(!client.Process.HasExited && client.Process.Id == pid, "Runner restart");
                        var stats = new Sample(client.Process.PrivateMemorySize64, client.Process.HandleCount);
                        usage.Add(stats);
                        Note(new { batch = line.Batches, key, pid, elapsed = wall.Elapsed.TotalSeconds, utc = DateTimeOffset.UtcNow,
                            product = p.Name, version, kind, stats.Private, stats.Handles, line.MaxBatchMs, line.MaxCancelMs, line.MaxRecoveryMs,
                            line.Reference.Measurements, line.Reference.Samples, line.Reference.Reports, line.Reference.ReviewOnly });
                        Ensure(stats.Private <= 512*MiB && stats.Handles <= 1024, "absolute resource limit");
                    }
                    ++cycle;
                    if (cycle == 1 || cycle % 5 == 0)
                    {
                        line.Frozen();
                        Console.WriteLine($"{mode} {wall.Elapsed:hh\\:mm\\:ss} {line.Batches} batches {line.Records.Count} serials; " +
                            $"last {usage[^1].Private / (double)MiB:F1} MiB / {usage[^1].Handles} handles; " +
                            $"max cancel {line.MaxCancelMs:F1} ms recovery {line.MaxRecoveryMs:F1} ms");
                    }
                }
                wall.Stop();
            }

            Ensure(All.All(p => line.Counts[p.Name] >= target/4) && line.States["已取消"] == line.Batches/2 &&
                line.States["异常"] == line.Batches/4 && line.States["超限"] == line.Batches/2 &&
                line.States["合格"] == line.Batches * 11/4 && line.Reference.Reports == line.Records.Count &&
                line.Reference.ReviewOnly == line.States["异常"] + line.States["已取消"], "outcome totals");
            var first = usage.Skip(32).Take(32);
            var last = usage.TakeLast(32);
            double baselineBytes = Median(first.Select(m => (double)m.Private));
            double finalBytes = Median(last.Select(m => (double)m.Private));
            double baselineHandles = Median(first.Select(m => (double)m.Handles));
            double finalHandles = Median(last.Select(m => (double)m.Handles));
            double privateGrowth = (finalBytes - baselineBytes) / MiB;
            double handleGrowth = finalHandles - baselineHandles;
            Ensure(privateGrowth <= 128 && handleGrowth <= 64, "private memory or handle growth limit");
            Console.WriteLine("Reopening all history after Runner exit...");
            var replay = Stopwatch.StartNew();
            line.Reopen();
            replay.Stop();
            var audit = Stopwatch.StartNew();
            line.VerifyReports(log);
            audit.Stop();
            var result = new
            {
                status = "passed", mode, startUtc, elapsed = wall.Elapsed.TotalSeconds, line.Batches, unique = line.Records.Count,
                line.Counts, line.States, line.Reference.Measurements, line.Reference.Samples, line.Reference.Reports,
                line.Reference.ReviewOnly, line.Reference.Maxima, baselineBytes, finalBytes, privateGrowth,
                baselineHandles, finalHandles, handleGrowth, peakBytes = usage.Max(m => m.Private), peakHandles = usage.Max(m => m.Handles),
                line.MaxBatchMs, line.MaxCancelMs, line.MaxRecoveryMs, replaySeconds = replay.Elapsed.TotalSeconds,
                auditSeconds = audit.Elapsed.TotalSeconds
            };
            Note(result);
            Console.WriteLine(JsonSerializer.Serialize(result));
        }
        catch (Exception e)
        {
            Note(new { status = "failed", line.Batches, elapsed = wall.Elapsed.TotalSeconds, why = e.Message });
            throw;
        }
    }
}
