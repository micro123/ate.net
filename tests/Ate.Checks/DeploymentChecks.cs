using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Ate;
using Ate.Scripts;
using SimpleSharp.TestEngine;

internal static class DeploymentChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Deploy: " + message);
    }

    internal static string Tool(bool accept, params string[] args) =>
        Python("tools/deploy.py", 60, accept, args);

    internal static string Python(string script, int timeoutSeconds, bool accept, params string[] args)
    {
        var info = new ProcessStartInfo("python3")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        info.Environment["PYTHONUTF8"] = "1";
        info.StandardOutputEncoding = Encoding.UTF8;
        info.ArgumentList.Add(script);
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutSeconds * 1000)) { process.Kill(true); process.WaitForExit(); throw new TimeoutException(script); }
        Check(process.ExitCode == (accept ? 0 : 2), script + " " + string.Join(' ',args) + stderr.Result);
        return stdout.Result.Trim();
    }

    private static Process Launch(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info)!;
    }

    internal static void Window(string exe, string data, string extra)
    {
        bool visual = extra.EndsWith(".atevis",StringComparison.OrdinalIgnoreCase);
        using var gui = extra == "--lab" || visual ? Launch(exe, "--data-root", data, "--runner-data", Path.Combine(data, "review"), extra)
            : Launch(exe, "--data-root", data, extra);
        var errors = gui.StandardError.ReadToEndAsync();
        try
        {
            Check(gui.WaitForInputIdle(20000), "GUI did not become idle");
            Check(SpinWait.SpinUntil(() =>
            {
                gui.Refresh();
                return gui.HasExited || (gui.MainWindowHandle != IntPtr.Zero && gui.MainWindowTitle.Contains(Path.GetFileNameWithoutExtension(exe)[4..]));
            }, 15000) && !gui.HasExited, "no independent window " + Path.GetFileName(exe));
            if (extra == "--lab")
                Check(SpinWait.SpinUntil(() => File.Exists(Path.Combine(data, "studio.json")), 10000), "Studio not initialized");
            if (visual)
                Check(SpinWait.SpinUntil(() => File.Exists(Path.Combine(data, "visual", "recent.txt")),10000),
                    "visual project not opened");
            Check(!gui.WaitForExit(500) && gui.Responding && gui.CloseMainWindow(), $"cannot close {Path.GetFileName(exe)}");
            Check(gui.WaitForExit(15000), $"timeout closing {Path.GetFileName(exe)}");
            Check(gui.ExitCode == 0, $"{Path.GetFileName(exe)} exited {gui.ExitCode}, {errors.Result}");
            Console.WriteLine($"{Path.GetFileName(exe)} native window opened and closed");
            if (extra == "--lab")
                Check(File.Exists(Path.Combine(data, "projects", "VirtualLab", "flow.js")), "fresh Studio user data");
            else if (visual)
                Check(File.ReadAllLines(Path.Combine(data,"visual","recent.txt")).First() == Path.GetFullPath(extra),
                    "unexpected recent project");
            else Check(!Directory.Exists(data) || !Directory.EnumerateDirectories(data).Any(), "load started execution");
        }
        finally { if (!gui.HasExited) { gui.Kill(true); gui.WaitForExit(); } }
    }

    private static void LegacyBatch(string exe, string storage, string legacy, string prefix)
    {
        var before = Stopwatch.StartNew();
        using var client = new RunnerClient(storage, exe);
        var restored = client.Request("status");
        if (restored.Finished)
        {
            // Current hosts restore the last completed batch until the operator changes parts.
            // Older hosts may have no such state. Never dismiss an unrelated or incomplete run.
            Check(restored.Loaded && !restored.AnyRunning && !restored.AnyReceipt && !restored.ReceiptPending &&
                restored.Digest == RunPackage.Open(legacy).Digest && Directory.Exists(restored.LastDirectory),
                "unexpected recovery after version switch");
            Check(!client.Load(legacy, expected:false).Ok, "recovered batch must stay visible until next");
            client.Request("next");
        }
        var loaded = client.Load(legacy);
        Check(!loaded.Running && loaded.Digest == RunPackage.Open(legacy).Release.Digest, "legacy snapshot");
        client.Prepare(prefix);
        client.Request("start");
        var done = client.Request("wait");
        Check(done.Finished && Directory.Exists(done.LastDirectory), "no history");
        var archive = new RunArchive(storage);
        var rows = archive.SearchAsync(prefix).Result.Rows;
        bool sample = loaded.Title.Contains("VirtualLab");
        Check(rows.Length == 4 && rows.All(r => r.Simulation && r.Complete &&
            r.Verdict == (sample && r.Station == "D" ? TestVerdict.Fail : TestVerdict.Pass) &&
            archive.ReadAsync(r.Key).Result is { ReportVerified:true, IntegrityVerified:true }), "legacy evidence");
        Check(before.Elapsed.TotalSeconds < 30, "cold load over 30 s");
        Console.WriteLine($"{prefix} {loaded.Title} {loaded.Digest![..12]} 4/4 verified in {before.ElapsedMilliseconds} ms");
    }

    // Desktop distribution tests execute the installed hosts directly.
    internal static string HostRid => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 when OperatingSystem.IsLinux() => "linux-x64",
        Architecture.X64 when OperatingSystem.IsWindows() => "win-x64",
        _ => throw new PlatformNotSupportedException("Desktop distribution tests require Linux or Windows x64.")
    };

    private static void Pack(string version, string output)
    {
        if (HostRid == "win-x64")
        {
            Console.WriteLine(Tool(true, "pack", "--version", version, "--output", output));
            return;
        }
        foreach (string app in new[] { "Ate.Studio", "Ate.Runner", "Ate.Runner.Headless" })
            Console.WriteLine(Tool(true, "pack", "--app", app, "--rid", HostRid, "--version", version, "--output", output));
    }

    public static void Run(string root, string[] args)
    {
        Directory.CreateDirectory(root);
        string? Param(string key) => args.FirstOrDefault(v => v.StartsWith(key + "="))?[(key.Length+1)..];
        string legacy = Path.GetFullPath(Param("--legacy") ?? PluginChecks.Fixture + "/legacy-run.json");
        string previous = Param("--previous") ?? Path.Combine(root, "previous");
        if (Param("--previous") == null) Pack("previous", previous);
        string release = Param("--distribution") ?? Path.Combine(root, "release");
        if (Param("--distribution") == null) Pack("candidate", release);
        string studioHome = Path.Combine(root, "Studio 安装");
        string runnerHome = Path.Combine(root, "Runner 安装");
        string storage = Path.Combine(root, "data");
        string RunnerZip(string path) => Path.Combine(path, $"Ate.Runner-{HostRid}.zip");
        string StudioZip(string path) => Path.Combine(path, $"Ate.Studio-{HostRid}.zip");
        string Install(string zip, string home) => Tool(true, "install", zip, home);
        var oldRunner = Install(RunnerZip(previous), runnerHome);
        var oldStudio = Install(StudioZip(previous), studioHome);
        Tool(false, "rollback", runnerHome);
        LegacyBatch(oldRunner, storage, legacy, "OLD-");
        var runner = Install(RunnerZip(release), runnerHome);
        var studio = Install(StudioZip(release), studioHome);
        Check(oldRunner != runner && oldStudio != studio, "different generations");
        Check(Install(RunnerZip(release), runnerHome) == runner, "idempotent install");
        Tool(false, "install", StudioZip(release), runnerHome);
        string broken = Path.Combine(root, "broken.zip");
        File.Copy(RunnerZip(release), broken);
        using (var archive = ZipFile.Open(broken, ZipArchiveMode.Update))
        {
            using var dll = archive.GetEntry("Ate.Engine.dll")!.Open();
            dll.WriteByte(0);
        }
        Tool(false, "install", broken, runnerHome);
        Check(Tool(true, "locate", runnerHome) == runner, "failed switch changed installation");
        Check(!Directory.EnumerateFiles(Path.GetDirectoryName(runner)!, "*.*").Any(p =>
            p.Contains("Studio") || p.Contains("Checks") || p.EndsWith(".js") || p.EndsWith(".pdb")), "runner extras");
        var gain = Path.Combine(root, "gain.ateplugin");
        using (var process = Launch(studio, "--pack-plugin", Path.GetFullPath(PluginChecks.Fixture + "/gain"), gain))
        {
            if (!process.WaitForExit(20000)) { process.Kill(true); process.WaitForExit(); throw new TimeoutException("pack plugin"); }
            Check(process.ExitCode == 0 && PluginCatalog.Inspect(gain).Package.Plugin.Id == "gain", "clean CLI");
        }
        if (args.Contains("--win32"))
        {
            Window(studio, Path.Combine(root, "dev-data"), "--lab");
            Window(runner, Path.Combine(root, "op-data"), legacy);
        }
        LegacyBatch(runner, storage, legacy, "NEW-");
        Check(Tool(true, "rollback", runnerHome) == oldRunner && Tool(true, "rollback", studioHome) == oldStudio, "rollback pair");
        LegacyBatch(oldRunner, storage, legacy, "BACK-");
        Check(new RunArchive(storage).SearchAsync("").Result.Rows.Length == 12, "history lost across rollback");
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(runner)!, "SimpleSharp.Gui.Pinyin-LICENSE.txt"), "\ndamage");
        Tool(false, "rollback", runnerHome);
        Check(Tool(true, "locate", runnerHome) == oldRunner, "damaged previous changed active version");
        if (HostRid == "linux-x64")
        {
            string headlessHome = Path.Combine(root, "Headless 安装");
            string data = Path.Combine(root, "service-data");
            string Headless(string folder) => Path.Combine(folder, $"Ate.Runner.Headless-{HostRid}.zip");
            string oldService = Install(Headless(previous), headlessHome);
            LegacyBatch(oldService, data, legacy, "SVC-OLD-");
            string service = Install(Headless(release), headlessHome);
            Check(service != oldService, "headless generation unchanged");
            LegacyBatch(service, data, legacy, "SVC-NEW-");
            Check(Tool(true, "rollback", headlessHome) == oldService, "headless rollback");
            LegacyBatch(oldService, data, legacy, "SVC-BACK-");
            Check(new RunArchive(data).SearchAsync("").Result.Rows.Length == 12, "headless history lost across rollback");
        }
        Console.WriteLine($"{HostRid} independent install, corruption rejection, older package execution and rollback passed.");
    }
}
