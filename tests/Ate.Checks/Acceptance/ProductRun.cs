using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Ate;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using static VirtualProduct;

internal sealed record ProductVersion(VirtualProduct Product, string Path, RunPackage Package)
{
    internal ScriptRelease Release => Package.Release;
    internal static ProductVersion Open(VirtualProduct product, int version, string directory)
    {
        string path = System.IO.Path.Combine(directory, product.Filename(version));
        var image = RunPackage.Open(path);
        var expected = product.Input();
        if (version == 2) expected = Revision(expected);
        var snapshot = image.Release.Source;
        Ensure(image.Release.Version == version && image.Release.Name == product.Name && image.Operation.Prefix == product.Prefix &&
            image.Operation.Unique && image.Operation.Review && image.Operation.Checks.Length == 2 &&
            snapshot.FileCount == expected.FileCount && snapshot.Plugins == null, product.Name + " package");
        for (int i = 0; i < expected.FileCount; ++i)
            Ensure(snapshot.FileName(i) == expected.FileName(i) && snapshot.Source(i).ReplaceLineEndings("\n") == expected.Source(i),
                $"{product.Name} v{version} changed {expected.FileName(i)}");
        return new(product, path, image);
    }
}

internal sealed class ProductRun
{
    internal readonly string Storage;
    internal readonly string Runner;
    internal readonly ProductReference Reference = new();
    internal readonly HashSet<Guid> BatchIds = [];
    internal readonly Dictionary<string,RunKey> Records = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string,int> States = [];
    internal readonly Dictionary<string,int> Counts = [];
    internal double MaxCancelMs, MaxRecoveryMs, MaxBatchMs;
    private readonly Dictionary<string,string> _binaries;
    private readonly RunArchive _archive;
    private readonly Dictionary<string,string> _packages;
    private readonly Dictionary<(string Name, int Version),ProductVersion> _products;
    private readonly Dictionary<string,PlanIdentity> _plans = [];
    private long? _recovering;
    private string? _previous;
    internal int Batches => BatchIds.Count;

    internal ProductRun(string storage, string runner, string packages)
    {
        Storage = storage;
        _archive = new(storage);
        Runner = runner;
        _binaries = Fingerprint(Path.GetDirectoryName(runner)!);
        _packages = Fingerprint(packages);
        _products = (from p in All from version in Enumerable.Range(1, 3)
                     select ProductVersion.Open(p, version, packages))
            .ToDictionary(v => (v.Product.Name, v.Release.Version));
        foreach (var p in All)
            Ensure(Get(p, 1).Release.Digest == Get(p, 3).Release.Digest && Get(p, 2).Release.Digest != Get(p, 3).Release.Digest,
                "revision isolation");
    }

    internal ProductVersion Get(VirtualProduct p, int version) => _products[(p.Name, version)];

    private static Dictionary<string,string> Fingerprint(string directory) =>
        Directory.EnumerateFiles(directory).ToDictionary(f => f, f =>
        {
            using var source = File.OpenRead(f);
            return Convert.ToHexString(SHA256.HashData(source));
        });

    internal void Frozen()
    {
        foreach (var expected in new[] { _binaries, _packages })
        {
            var current = Fingerprint(Path.GetDirectoryName(expected.Keys.First())!);
            Ensure(expected.Count == current.Count && expected.All(x => current.GetValueOrDefault(x.Key) == x.Value),
                "installed host, framework or package changed");
        }
    }

    internal RunnerClient Start() => new(Storage, Runner);

    private void NoWorkers(int parent)
    {
        foreach (var process in Process.GetProcessesByName("Ate.Runner"))
        using (process)
        {
            if (process.Id == parent) continue;
            try
            {
                Ensure(!StringComparer.OrdinalIgnoreCase.Equals(process.MainModule?.FileName, Runner),
                    $"Worker {process.Id} remains after batch");
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
        }
    }

    internal static string[] Serials(VirtualProduct p, string batch, string kind, int rotate = 0)
    {
        string[] modes = kind switch
        {
            "mixed" => ["OK", "OUT", "ERR", "OK"],
            "limits" => ["OUT", "OK", "OUT", "OK"],
            "cancel" => ["WAIT", "WAIT", "WAIT", "WAIT"],
            "normal" => ["OK", "OK", "OK", "OK"],
            _ => throw new ArgumentException(kind)
        };
        return Enumerable.Range(0, 4).Select(i => $"{p.Prefix}{batch}-{modes[(i + rotate) % 4]}-{(char)('A' + i)}").ToArray();
    }

    internal static string Outcome(string serial) => serial.Contains("-WAIT-") ? "已取消" :
        serial.Contains("-ERR-") ? "异常" : serial.Contains("-OUT-") ? "超限" : "合格";

    // A rollback to v1 source in a v3 envelope has the same source digest.
    // Verify the entire package before admitting any serial, and through completion.
    private static bool Matches(RunnerReply state, ProductVersion plan) =>
        state.Loaded && state.PackageId == plan.Package.PackageId && state.Digest == plan.Release.Digest &&
        state.StationProfileHash == plan.Package.Stations.Digest;

    private static void Load(RunnerClient client, ProductVersion plan)
    {
        var loaded = client.Load(plan.Path);
        Ensure(loaded is { Loaded:true, Running:false, Finished:false, NeedsCheck:true, ReceiptPending:false, LastDirectory:null } &&
            loaded.Serials.All(string.IsNullOrEmpty) && loaded.States.All(s => s == "等待") &&
            Matches(loaded, plan) && loaded.Order == plan.Package.Operation.Order &&
            loaded.Layout == plan.Package.Operation.Layout && loaded.Prefix == plan.Product.Prefix &&
            loaded.Title.Contains($"v{plan.Release.Version}") && loaded.Title.Contains(plan.Product.Name), "load " + loaded.Status);
    }

    private static void Confirm(RunnerClient client, ProductVersion plan, string[] serials)
    {
        var current = client.Request("scan", serials:serials);
        foreach (string check in plan.Package.Operation.Checks)
        {
            Ensure(current.NeedsCheck && current.Prompt.Contains(check) && current.Serials.SequenceEqual(serials), "wrong preflight");
            current = client.Request("confirm");
        }
        Ensure(!current.Running && !current.NeedsCheck && !current.Finished, "confirm auto-start");
    }

    internal void RejectRepeat(RunnerClient client, VirtualProduct product, string[] prior)
    {
        var plan = Get(product, 3);
        Load(client, plan);
        Confirm(client, plan, prior.Select(s => s.ToLowerInvariant()).ToArray());
        client.Request("start");
        var rejected = client.Request("wait", expected:false);
        Ensure(!rejected.Finished && !rejected.Running && rejected.LastDirectory == null && rejected.NeedsCheck &&
            rejected.Status.Contains("先前已接纳"), "accepted identifier reused on restart " + rejected.Status);
    }

    private static async Task<Guid[]> ReadIds(string directory)
    {
        await using var data = new TestDataStore(Path.Combine(directory, "data"));
        return TestHistory.RunIds(data).ToArray();
    }

    internal Guid CheckBatch(ProductVersion plan, string directory, string[] serials, string[] states)
    {
        Guid batch = Guid.ParseExact(Path.GetFileName(directory), "N");
        Ensure(BatchIds.Add(batch) && Path.GetFullPath(Path.GetDirectoryName(directory)!) == Path.GetFullPath(Storage),
            "batch location or duplicate");
        var info = JsonSerializer.Deserialize<OperatorAdmission>(File.ReadAllBytes(Path.Combine(directory, "operation.json")))!;
        var stations = serials.Select((s,i) => new StationInput("ABCD"[i].ToString(), s)).ToArray();
        Ensure(info.Batch == batch && info.Version == plan.Release.Version && info.Project == plan.Release.Name &&
            info.Digest == plan.Release.Digest && info.Confirmed.SequenceEqual(plan.Package.Operation.Checks) &&
            info.Stations.SequenceEqual(stations), "admission mismatch " + batch);
        var runs = ReadIds(directory).GetAwaiter().GetResult();
        Ensure(runs.Length == 4 && runs.Distinct().Count() == 4, "record count " + batch);
        var seen = new HashSet<string>();
        foreach (Guid id in runs)
        {
            var key = new RunKey(batch, id);
            var record = _archive.ReadAsync(key).GetAwaiter().GetResult();
            var result = record.Run;
            var slot = Array.FindIndex(stations, s => s.Id == result.StationId);
            var source = new PlanIdentity(info.Project, info.Version, info.Digest);
            Ensure(slot >= 0 && seen.Add(result.StationId) && result.StationRunId == id &&
                result.DutId == serials[slot] && PlanIdentity.Of(result) == source &&
                Records.TryAdd(result.DutId, key), "serial and plan " + result.DutId);
            _plans.Add(result.DutId, source);
            string outcome = Outcome(result.DutId);
            Ensure(states[slot].StartsWith(outcome), $"{result.DutId} expected {outcome}, got {states[slot]} " +
                (result.State == TestRunState.Error ? string.Join(' ', result.Errors) : ""));
            Reference.Verify(plan.Product, info.Version, record);
            States[outcome] = States.GetValueOrDefault(outcome) + 1;
        }
        Counts[info.Project] = Counts.GetValueOrDefault(info.Project) + 1;
        return batch;
    }

    internal static void CheckReceipt(string directory, ProductVersion plan)
    {
        var info = JsonSerializer.Deserialize<OperatorAdmission>(File.ReadAllBytes(Path.Combine(directory, "operation.json")))!;
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "review.json")));
        var data = receipt.RootElement;
        Ensure(data.GetProperty("BatchId").GetGuid() == info.Batch &&
            data.GetProperty("PackageId").GetString() == plan.Package.PackageId &&
            data.GetProperty("StationProfileHash").GetString() == plan.Package.Stations.Digest &&
            data.GetProperty("Package").GetString() == info.Digest &&
            data.GetProperty("Reviewed").GetDateTimeOffset() >= info.Accepted &&
            data.GetProperty("Stations").Deserialize<StationInput[]>()!.SequenceEqual(info.Stations), "wrong review data");
    }

    private long Cancel(RunnerClient client, ProductVersion plan)
    {
        bool Started() => Directory.Exists(Storage) && Directory.EnumerateDirectories(Storage).Any(d =>
            Guid.TryParseExact(Path.GetFileName(d), "N", out Guid id) && !BatchIds.Contains(id) && File.Exists(Path.Combine(d, "data", "store.id")));
        var opening = Stopwatch.StartNew();
        while (!Started())
        {
            Ensure(opening.Elapsed.TotalSeconds <= 15, "cancel never reached live simulated stations");
            Thread.Sleep(100);
        }
        // The WAIT input holds the first simulated operation for 5 s. Cancel while the workers own the request.
        Thread.Sleep(400);
        var other = Get(plan.Product, plan.Release.Version == 1 ? 2 : 1);
        Ensure(client.Request("status").Running, "cancel missed active batch");
        var refused = client.Load(other.Path, expected:false);
        Ensure(refused.Running && Matches(refused, plan), "package changed during run");
        var requested = Stopwatch.GetTimestamp();
        client.Request("cancel");
        return requested;
    }

    internal Guid Batch(RunnerClient client, ProductVersion plan, string[] ids, string kind)
    {
        bool recovery = _recovering.HasValue;
        Ensure(!recovery || (kind == "normal" && _previous == plan.Product.Name), "expected same-product recovery");
        Load(client, plan);
        Confirm(client, plan, ids);
        var watch = Stopwatch.StartNew();
        var started = client.Request("start");
        Ensure(started.Running && Matches(started, plan), "start " + started.Status);
        long cancel = kind == "cancel" ? Cancel(client, plan) : 0;
        var finished = client.Request("wait");
        if (cancel != 0)
        {
            MaxCancelMs = Math.Max(MaxCancelMs, Stopwatch.GetElapsedTime(cancel).TotalMilliseconds);
            Ensure(MaxCancelMs <= 5000 && finished.Status.Contains("取消"), $"cancel {MaxCancelMs} ms");
        }
        double elapsed = watch.Elapsed.TotalMilliseconds;
        MaxBatchMs = Math.Max(MaxBatchMs, elapsed);
        if (recovery)
        {
            double ms = Stopwatch.GetElapsedTime(_recovering!.Value).TotalMilliseconds;
            MaxRecoveryMs = Math.Max(MaxRecoveryMs, ms);
            Ensure(ms <= 15_000 && finished.States.All(s => s.StartsWith("合格")), $"recovery {ms} ms");
        }
        _recovering = kind is "mixed" or "cancel" ? Stopwatch.GetTimestamp() : null;
        _previous = plan.Product.Name;
        Ensure(finished is { Running:false, Finished:true, ReceiptPending:true, LastDirectory:not null } &&
            finished.Serials.SequenceEqual(ids) && Matches(finished, plan), "finish " + finished.Status);
        var folder = finished.LastDirectory!;
        var batch = CheckBatch(plan, folder, ids, finished.States);
        client.Next();
        CheckReceipt(folder, plan);
        NoWorkers(client.Process.Id);
        return batch;
    }

    // The harness owns this directory and removes it on return. Audit while the Runner
    // is closed and before cleanup, so the result never depends on a second terminal.
    internal void VerifyReports(string? journal = null)
    {
        List<string> args = ["--admissions", Storage, "--reports"];
        if (journal != null) args.AddRange(["--journal", journal]);
        string json = DeploymentChecks.Python("tools/validation/check-product-reports.py", 1800, true, [.. args]);
        using var report = JsonDocument.Parse(json);
        int Count(string key) => report.RootElement.TryGetProperty(key, out var value) ? value.GetInt32() : 0;
        Ensure(Count("batches") == Batches && Count("serials") == Records.Count &&
            Count("measurements") == Reference.Measurements && Count("samples") == Reference.Samples &&
            Count("reports") == Reference.Reports && Count("Pass") == States.GetValueOrDefault("合格") &&
            Count("Fail") == States.GetValueOrDefault("超限") && Count("Error") == States.GetValueOrDefault("异常") &&
            Count("Cancelled") == States.GetValueOrDefault("已取消") &&
            Counts.All(pair => report.RootElement.GetProperty("projects").GetProperty(pair.Key).GetInt32() == pair.Value),
            "independent report totals " + json);
        Console.WriteLine("Independent admissions, receipts, JSON, CSV, HTML and raw samples verified: " + json);
    }

    internal void Reopen()
    {
        Ensure(!_recovering.HasValue, "no recovery batch");
        Frozen();
        NoWorkers(-1);
        var index = _archive.SearchAsync("").GetAwaiter().GetResult();
        Ensure(index.Rows.Length == Records.Count && Records.Count == Batches * 4 && index.Unavailable == 0 && index.Processing == 0,
            $"reopen history {index.Rows.Length} vs {Records.Count}, {index.Unavailable} missing");
        foreach (var row in index.Rows)
            Ensure(row.Simulation && Records.GetValueOrDefault(row.Serial) == row.Key &&
                row.Plan == _plans[row.Serial], "reopen plan " + row.Serial);
        foreach (var group in index.Rows.GroupBy(x => x.Plan))
        {
            var row = group.Last();
            var first = _archive.ReadAsync(row.Key).GetAwaiter().GetResult();
            Ensure(first.ReportVerified && PlanIdentity.Of(first.Run) == group.Key, "oldest record " + row.Serial);
        }
    }
}
