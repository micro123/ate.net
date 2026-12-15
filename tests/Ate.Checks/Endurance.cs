using Ate;
using SimpleSharp.TestEngine;

internal static class Endurance
{
    public static async Task RunAsync(string root, int cycles)
    {
        if (cycles is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(cycles));
        string directory = Path.Combine(root, "cycles");
        var profile = new ProgramCatalog(directory).Read().Active;
        var start = System.Diagnostics.Stopwatch.StartNew();
        await using (var line = await LineSession.OpenAsync(directory, profile, true))
        {
            for (int i = 0; i < cycles; ++i)
            {
                var tasks = new[] { "A", "B", "C", "D" }.Select(id => line.Start(id, $"SERIES-{i}-{id}", false)).ToArray();
                var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(45));
                foreach (string station in new[] { "A", "B", "C", "D" }) line.Retire(station);
                await line.Rotation;
                if (i == 15)
                {
                    try { line.Start("A", "SERIES-0-A", false).GetAwaiter().GetResult(); throw new Exception("duplicate across storage segments"); }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("已接纳")) { }
                }
                if (results.Any(r => !r.EvidenceComplete || !r.Simulation || r.State != TestRunState.Completed) ||
                    results.Count(r => r.Verdict == TestVerdict.Pass) != 3 || results[3].Verdict != TestVerdict.Fail)
                    throw new InvalidOperationException($"Unexpected cycle {i+1}. " + string.Join(" | ", results.Select(r =>
                        $"{r.StationId} {r.State} {r.Verdict} {r.EvidenceComplete} {string.Join(" ",r.Errors)} {string.Join(" ",r.Steps.SelectMany(s => s.Diagnostics))}")));
                if ((i+1) % 10 == 0) Console.WriteLine($"{i+1} cycles, {start.Elapsed.TotalSeconds:F1} s");
            }
        }
        var summary = QualitySummary.From((await new RunArchive(directory).SearchAsync("SERIES-")).Rows);
        if (summary.Total != cycles * 4 || summary.Passed != cycles * 3 || summary.Failed != cycles || summary.Review != 0)
            throw new InvalidOperationException(summary.ToString());
        Console.WriteLine($"Continuous simulation: {cycles} cycles, {start.Elapsed.TotalSeconds:F1} s. {summary}");
    }
}
