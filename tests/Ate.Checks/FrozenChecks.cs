using System.Diagnostics;
using Ate;

internal static class FrozenChecks
{
    internal static RunArchive Batch(string package, string output, string prefix, bool published, int exitCode)
    {
        var input = "ABCD".Select(s => new StationInput(s.ToString(), prefix + s)).ToArray();
        if (published)
        {
            using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath("build/managed/publish/Ate.Runner/release/Ate.Runner.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "--run", package, output, input[0].Serial, input[1].Serial, input[2].Serial, input[3].Serial }
            })!;
            if (!process.WaitForExit(45000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                throw new TimeoutException("Published Runner timed out");
            }
            if (process.ExitCode != exitCode) throw new Exception($"{prefix} exit {process.ExitCode}, expected {exitCode}");
        }
        else RunPackage.Open(package).RunAsync(output, input, default).GetAwaiter().GetResult();
        return new RunArchive(output);
    }
}
