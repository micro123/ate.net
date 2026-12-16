using System.Diagnostics;
using System.Text.Json;
using static VirtualProduct;

internal static class ProductAcceptance
{
    internal static void Run(string root, string output, string[] args)
    {
        string? Option(string key) => args.SingleOrDefault(s => s.StartsWith(key + "="))?[(key.Length+1)..];
        string distribution = Path.GetFullPath(Option("--distribution") ?? "build/managed/publish");
        if (Option("--results") is { } destination)
        {
            output = Directory.CreateDirectory(destination).FullName;
        }
        var studio = Path.Combine(root, "author");
        var packages = Path.Combine(root, "packages");
        var storage = Path.Combine(root, "line");
        Author(studio, packages, output, args);
        Directory.Delete(studio, recursive:true);
        var runner = DeploymentChecks.Tool(true, "install", Path.Combine(distribution, "Ate.Runner-win-x64.zip"),
            Path.Combine(root, "installed"));
        var trials = new ProductRun(storage, runner, packages);
        if (args.Any(s => s.StartsWith("--stress=") || s.StartsWith("--soak-hours=")))
        {
            ProductEndurance.Run(trials, output, args);
            return;
        }
        var watch = Stopwatch.StartNew();
        using (var client = trials.Start())
        {
            foreach (var p in All)
            {
                void Batch(int version, string key, string kind) =>
                    trials.Batch(client, trials.Get(p, version), ProductRun.Serials(p, key, kind), kind);
                Batch(1, "REF", "mixed");
                Batch(1, "REC", "normal");
                Batch(2, "ALT", "limits");
                Batch(3, "CAN", "cancel");
                Batch(3, "RST", "normal");
                Console.WriteLine($"{p.Name} pass, limits, error, revision, rollback, cancel and recovery verified. " +
                    $"{trials.Reference.Measurements} measurements, {trials.Reference.Samples} samples so far");
            }
        }
        using (var restarted = trials.Start())
        {
            foreach (var p in All)
            {
                trials.RejectRepeat(restarted, p, ProductRun.Serials(p, "REF", "mixed"));
                trials.Batch(restarted, trials.Get(p, 1), ProductRun.Serials(p, "NEW", "normal"), "normal");
            }
        }
        trials.Reopen();
        Ensure(trials.Batches == 24 && trials.Records.Count == 96 && trials.States["合格"] == 64 &&
            trials.States["超限"] == 12 && trials.States["异常"] == 4 && trials.States["已取消"] == 16, "totals");
        Console.WriteLine($"End-to-end {watch.Elapsed.TotalSeconds:F2}s {trials.Batches} batches {trials.Records.Count} unique IDs; " +
            $"max batch {trials.MaxBatchMs:F1}, cancel {trials.MaxCancelMs:F1}, recovery {trials.MaxRecoveryMs:F1} ms");
        Console.WriteLine($"Verified {trials.Reference.Reports} reports, {trials.Reference.ReviewOnly} review, " +
            $"{trials.Reference.Measurements} measurements and {trials.Reference.Samples} samples");
        Console.WriteLine("Maximum errors " + JsonSerializer.Serialize(trials.Reference.Maxima));
        ProductDesktop.Operator(new ProductRun(Path.Combine(root,"gui-line"), runner, packages), output, args);
        ProductDesktop.Review(trials, Path.Combine(root,"review"), output, args);
        if (args.Contains("--sample-products")) ProductSamples.Export(root, trials, distribution);
    }
}
