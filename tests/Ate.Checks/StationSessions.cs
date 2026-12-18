using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Ate;
using Ate.Scripts;

internal static partial class StationChecks
{
    private static void Sessions(string root)
    {
        var folder = Path.Combine(root, "工位 sessions");
        string profile = Path.Combine(root, "session.atestations");
        var program = Project() with { Operator = OperatorPlan.Default with
            { Prefix = "SN-", Unique = true, Review = true, Checks = ["核对接线"] } };
        string package = RunPackage.Publish(root, program);
        string binary = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Ate.Runner.exe" : "Ate.Runner");
        void Run(int expected, params string[] args)
        {
            var info = new ProcessStartInfo(binary)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
                StandardOutputEncoding = new UTF8Encoding(false, true), StandardErrorEncoding = Encoding.UTF8
            };
            foreach (string value in new[] { "--stations", profile, "--run", args[0], folder }.Concat(args.Skip(1)))
                info.ArgumentList.Add(value);
            using var process = Process.Start(info)!;
            if (!process.WaitForExit(30000)) { process.Kill(true); throw new TimeoutException(); }
            Check(process.ExitCode == expected, "Runner --run " + process.StandardError.ReadToEnd());
            if (expected == 0) Check(Directory.Exists(process.StandardOutput.ReadToEnd().Trim()), "output directory");
        }

        Profile(InstrumentAccess.Exclusive).Save(profile);
        using (var legacy = new RunnerClient(folder, binary))
        {
            var old = RunPackage.Publish(root, program with { Operator = program.Operator with { Order = "DBCA" } });
            var state = legacy.Load(old);
            Check(state.Order == "DBCA" && state.ScanOrder.SequenceEqual(["D","B","C","A"]) &&
                state.StationIds.SequenceEqual(["A","B","C","D"]), "legacy scanner vs wire order");
            var configured = legacy.Request("configure", profile);
            Check(configured.StationIds.SequenceEqual(["S02","S01"]), "live local configuration");
            var unchanged = legacy.Request("configure", package, expected:false);
            Check(unchanged.Loaded && unchanged.StationIds.SequenceEqual(configured.StationIds), "invalid change is atomic");
            Check(legacy.Request("defaults").Order == "DBCA", "restore package station order");
        }
        using (var batch = new RunnerClient(folder, binary, profile))
        {
            var state = batch.Load(package);
            Check(state.Mode == "Batch" && state.StationIds.SequenceEqual(["S02","S01"]) &&
                state.ScanOrder.SequenceEqual(state.StationIds) && state.MaxParallel == 2, "batch capabilities");
            batch.Request("scan", serials:["SN-2"], expected:false, station:"S02");
            batch.Request("scan", serials:["SN-2"], expected:false);
            batch.Request("scan", serials:["SN-2","SN-1"]);
            batch.Request("start", expected:false);
            batch.Request("confirm");
            batch.Request("start");
            var done = batch.Request("wait");
            Check(done.ReceiptPending && done.Stations.All(s => s.Finished && s.State.StartsWith("合格")) &&
                done.Stations.Select(s => s.LastDirectory).Distinct().Count() == 1, "one batch " + done.Status);
            batch.Next();
        }
        string simple = RunPackage.Publish(root, Project());
        Run(0, simple, "unit02", "unit01");
        Run(2, simple, "unit02");
        Run(2, package, "SN-30", "SN-31");

        (Profile() with { Mode = StationMode.Independent }).Save(profile);
        Run(2, simple, "unit01");
        Run(2, simple, "--station", "unknown", "unit01");
        Run(0, simple, "--station", "S01", "unit01");
        using var client = new RunnerClient(folder, binary, profile);
        var opened = client.Load(package);
        Check(opened.Mode == "Independent" && opened.Digest == program.Digest(), "same package in independent mode");
        RunnerReply Send(string action, string station, bool expected = true) =>
            client.Request(action, station:station, expected:expected);
        RunnerReply Scan(string station, string value, bool expected = true) =>
            client.Request("scan", serials:[value], station:station, expected:expected);

        client.Request("start", expected:false);
        client.Request("scan", serials:["SN-no-station"], expected:false);
        Scan("BAD","SN-x",false);
        Scan("S02","SN-22");
        Send("confirm","S02");
        Scan("S01","unprefixed",false);
        Check(!Send("status","S02").NeedsCheck, "invalid scan on another station");
        Check(Scan("S01","sn-22",false).Serials[1] == "", "reject a duplicate at scan");
        Send("confirm","S01",false);
        Check(!Send("start","S01",false).Running, "cross-station duplicate");
        Scan("S01","SN-11");
        Send("start","S01",false);
        Send("confirm","S01");
        Send("start","S02");
        Send("start","S01");
        var a = Send("wait","S01");
        client.Load(simple, expected:false);
        client.Request("configure",profile,expected:false);
        client.Request("defaults",expected:false);
        Check(a.Finished && a.AnyReceipt && a.Station == "S01" && a.Stations[1].Serial == "SN-11" &&
            a.States[1].StartsWith("合格"), "independent result A " + a.Status);
        Send("next","S01",false);
        Send("review","S01");
        var b = Send("wait","S02");
        Check(b.ReceiptPending && b.States[0].StartsWith("合格") && b.LastDirectory != a.LastDirectory &&
            !b.Stations[1].ReceiptPending && !b.AnyRunning, "independent result B " + b.Status);
        var next = Send("next","S01");
        Check(next.Serials.SequenceEqual(["SN-22",""]) && next.AnyReceipt && !next.Finished && next.NeedsCheck, "one item replaced");
        Scan("S01", "SN-33");
        Send("confirm", "S01");
        Send("start", "S01");
        Check(Send("wait","S01").ReceiptPending && Send("status","S02").LastDirectory == b.LastDirectory,
            "one new unit while another is still pending review");
        Send("review","S02");
        foreach (var result in new[] {a, b})
        {
            string directory = result.LastDirectory!;
            var admission = JsonSerializer.Deserialize<OperatorAdmission>(File.ReadAllBytes(Path.Combine(directory,"operation.json")))!;
            Check(admission.Stations.Single().Id == result.Station && admission.Confirmed.SequenceEqual(program.Operator.Checks) &&
                File.Exists(Path.Combine(directory, "review.json")) && File.Exists(Path.Combine(directory, "stations.json")),
                "independent admission and receipt");
        }
        Send("next","S02");
        Scan("S02","SN-11");
        Send("confirm","S02");
        Send("start","S02");
        var reused = Send("wait","S02",false);
        Check(!reused.Finished && reused.NeedsCheck && reused.Status.Contains("先前已接纳"), "ledger follows serial across stations");
        Send("review","S01");
        client.Load(simple);
        Console.WriteLine("Runner process: batch, independent, per-item preflight, duplicate rejection, review and replacement passed");
    }
}
