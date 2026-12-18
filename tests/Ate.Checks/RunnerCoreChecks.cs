using System.Diagnostics;
using System.Text.Json;
using Ate;
using Ate.Runner;

internal static partial class StationChecks
{
    private static string Binary(string name) =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? name + ".exe" : name);

    private static string Manage(string exe, string data, params string[] commands)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("--manage");
        info.ArgumentList.Add(data);
        foreach (var arg in commands) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var result = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(10000)) { process.Kill(true); throw new TimeoutException(); }
        Check(process.ExitCode == 0, "management " + result.Result + process.StandardError.ReadToEnd());
        return result.Result;
    }

    internal static void Core(string root)
    {
        var data = Path.Combine(root, "uncreated", "sessions");
        var headless = Binary("Ate.Runner.Headless");
        var desktop = Binary("Ate.Runner");
        var package = RunPackage.Publish(root, Project());
        var next = RunPackage.Publish(root, Project());
        Check(RunPackage.Open(package).Digest == RunPackage.Open(next).Digest &&
            RunPackage.Open(package).PackageId != RunPackage.Open(next).PackageId, "distinct release identity");
        Guid id, boot;
        using (var host = new RunnerClient(data, headless))
        {
            host.Request("status");
            var status = JsonSerializer.Deserialize<JsonElement>(Manage(headless, data, "status"));
            id = status.GetProperty("RunnerId").GetGuid();
            boot = status.GetProperty("BootId").GetGuid();
            Check(!status.GetProperty("Listening").GetBoolean(), "opt-in only");
            var alias = data;
            if (!OperatingSystem.IsWindows())
            {
                var link = Directory.CreateSymbolicLink(Path.Combine(root, "link"), Path.GetDirectoryName(data)!);
                alias = Path.Combine(link.FullName, "sessions");
            }
            var info = new ProcessStartInfo(desktop) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            info.ArgumentList.Add("--service");
            info.ArgumentList.Add(alias);
            using var other = Process.Start(info)!;
            if (!other.WaitForExit(7500)) { other.Kill(true); throw new TimeoutException("second owner"); }
            Check(other.ExitCode == 2 && other.StandardError.ReadToEnd().Contains("已占用"), "cross-host exclusive access");
            host.Load(package);
            host.Request("scan", serials:["invalid"], expected:false);
            var discarded = host.Request("discard");
            Check(discarded.Serials.All(s => s == "") && !Directory.Exists(data), "discard without opening archive");
            host.Scan("SN-");
            host.Request("start");
            var done = host.Request("wait");
            Check(done.Finished && done.States.All(s => s.StartsWith("合格")), "headless batch " + done.Status);
            host.Request("next");
        }
        using (var restart = new RunnerClient(data, desktop))
        {
            restart.Request("status");
            var status = JsonSerializer.Deserialize<JsonElement>(Manage(headless, data, "status"));
            Check(id == status.GetProperty("RunnerId").GetGuid() && boot != status.GetProperty("BootId").GetGuid(), "instance vs boot");
            Manage(headless, data, "exit");
            Check(restart.Process.WaitForExit(5000), "exit while waiting for input");
        }
        Console.WriteLine("Runner lifecycle, local management, directory ownership, discard and headless batch passed");
    }
}
