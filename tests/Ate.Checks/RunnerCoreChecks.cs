using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Ate;
using Ate.Runner;
using Ate.Scripts;

internal static partial class StationChecks
{
    private static string Binary(string name) =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? name + ".exe" : name);

    private static string Manage(string exe, string data, params string[] commands)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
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
        var data = Path.Combine(root, "未生成记录", "sessions");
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
            var info = new ProcessStartInfo(desktop) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, StandardErrorEncoding = new UTF8Encoding(false, true) };
            info.ArgumentList.Add("--service");
            info.ArgumentList.Add(alias);
            using var other = Process.Start(info)!;
            if (!other.WaitForExit(7500)) { other.Kill(true); throw new TimeoutException("second owner"); }
            var diagnostic = other.StandardError.ReadToEnd();
            Check(other.ExitCode == 2 && diagnostic.Contains("已占用"), $"cross-host exclusive access ({other.ExitCode}): {diagnostic}");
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
        Recovery(root, headless, desktop);
        CancelAfterAdmission(root).GetAwaiter().GetResult();
        FailedSubmission(root).GetAwaiter().GetResult();
        FailedVerification(root).GetAwaiter().GetResult();
        CrashRecovery(root, headless);
    }

    private static void Recovery(string root, string headless, string desktop)
    {
        string storage = Path.Combine(root, "recovery");
        string profile = Path.Combine(root, "wired.atestations");
        (Profile() with { Mode = StationMode.Independent }).Save(profile);
        var source = Project() with { Operator = OperatorPlan.Default with { Checks = ["已接线"], Review = true } };
        string temporary = RunPackage.Publish(root, source);
        static RunnerReply Run(RunnerClient client, string id)
        {
            client.Request("scan", serials:["serial-" + id], station:id);
            client.Request("confirm", station:id);
            client.Request("start", station:id);
            return client.Request("wait", station:id);
        }

        using (var session = new RunnerClient(storage, headless, profile))
        {
            session.Load(temporary);
            var first = Run(session, "S01");
            var second = Run(session, "S02");
            Check(first.ReceiptPending && second.ReceiptPending, "independent pending receipts");
            session.Request("review", station:"S01");
            File.Delete(temporary);
            File.Delete(profile);
        }
        string receipt;
        using (var restored = new RunnerClient(storage, desktop))
        {
            var state = restored.Request("status");
            Check(state.Loaded && state.Stations.All(s => s.Finished) && state.Stations[0].ReceiptPending &&
                !state.Stations[1].ReceiptPending, "recover multiple receipts without source " + state.Status);
            restored.Request("start", station:"S01", expected:false);
            restored.Request("next", station:"S01");
            receipt = Path.Combine(state.Stations[0].LastDirectory!, "review.json");
            restored.Request("review", station:"S02");
            Check(!restored.Request("next", station:"S02").Loaded, "release recovery-only package");
        }

        (Profile() with { Mode = StationMode.Independent }).Save(profile);
        string original = RunPackage.Publish(root, source);
        string batch;
        using (var session = new RunnerClient(storage, headless, profile))
        {
            session.Load(original);
            var repeat = Run(session,"S02");
            batch = repeat.LastDirectory!;
            File.Copy(receipt, Path.Combine(batch, "review.json"));
        }
        using (var session = new RunnerClient(storage, desktop))
        {
            Check(!session.Request("status").Loaded, "replayed receipt blocks bench");
            session.Load(original, expected:false);
            var admin = JsonSerializer.Deserialize<JsonElement>(Manage(headless, storage, "status"));
            Check(admin.GetProperty("Holds").EnumerateObject().Count() == 1, "wrong-batch receipt retained for review");
        }
        File.Delete(Path.Combine(batch, "review.json"));
        using (var session = new RunnerClient(storage, headless))
        {
            Check(session.Request("status").Stations.Single(s => s.Id == "S02").ReceiptPending, "restore unreviewed");
            session.Request("review", station:"S02");
            session.Request("next", station:"S02");
        }
        var archive = new RunArchive(storage);
        var id = Guid.ParseExact(Path.GetFileName(batch), "N");
        using (RunnerPaths.BatchLock(RunnerPaths.State(storage), id))
        {
            var busy = archive.SearchAsync("").GetAwaiter().GetResult();
            Check(busy.Processing == 1 && busy.Unavailable == 0 && busy.Rows.Length == 2, "reading unrelated completed batches");
        }
        Check(archive.SearchAsync("").GetAwaiter().GetResult().Rows.Length == 3, "archive readable when released");
        Console.WriteLine("Multi-job receipt recovery, frozen wiring, wrong-batch receipt and archive locks passed");
    }
    private static async Task CancelAfterAdmission(string root)
    {
        using var instance = new RunnerInstance(Path.Combine(root, "cancel-at-admission"));
        var ledger = new RunnerLedger(instance);
        string visual = RunPackage.Publish(root,Ate.Visual.VisualExamples.LoadSweep());
        var source = new ScriptProject("function exchange(){return 0;}", "function evaluate(item,v){return v;}",
            "function* flow(){yield test('read','get',0,'identity','V',1,8);}");
        var script = new ScriptRelease("Cancel",1,source,source.Digest());
        var file = Path.Combine(root,"cancel.atepkg");
        File.WriteAllBytes(file,JsonSerializer.SerializeToUtf8Bytes(
            new RunPackage.Envelope(RunPackage.Format,script,RunPackage.Checksum(script))));
        foreach (string path in new[] {visual,file})
        {
            var package = RunPackage.Open(path,out var bytes);
            using var cancel = new CancellationTokenSource();
            var inputs = package.Stations.Ids.Select(id => new StationInput(id,"TEST-" + id)).ToArray();
            var batch = await ledger.Execute(Guid.NewGuid(),package,bytes,inputs,[],cancel.Token,
                admitted:_ => cancel.Cancel()).WaitAsync(TimeSpan.FromSeconds(20));
            Check(batch.DataFile?.Saved == true, "cancelled portable status " + batch.DataFile?.Message);
            using var saved = new Ate.DataFiles.PortableData(batch.DataFile!.File!);
            Check(saved.Stations.Length == inputs.Length && saved.Stations.All(s => s.Summary.State == SimpleSharp.TestEngine.TestRunState.Cancelled), "cancelled stations preserved");
            Check(!ledger.Blocked && batch.Results.Count == inputs.Length &&
                batch.Results.All(r => r.State == SimpleSharp.TestEngine.TestRunState.Cancelled &&
                    !r.Steps.Any(s => s.Outputs.ContainsKey("value"))), "every admitted station has a real cancellation");
            ledger.Handoff(batch.Id);
        }
        Console.WriteLine("Cancellation during admission preserves all station results in visual and script batches");
    }

    private static async Task FailedSubmission(string root)
    {
        var image = RunPackage.Open(RunPackage.Publish(root,Ate.Visual.VisualExamples.LoadSweep()));
        int events = 0;
        var failure = new IOException("injected journal write failure");
        image.Stations.Submitted = (_,_) => throw failure;
        try
        {
            await image.DebugAsync(Path.Combine(root,"unrecorded"),new("A","TEST-1"),
                new(Guid.NewGuid(),Guid.NewGuid(),image.PackageId), (_,_) =>
                {
                    Interlocked.Increment(ref events);
                    return Task.CompletedTask;
                }, default).WaitAsync(TimeSpan.FromSeconds(10));
            throw new Exception("missing journal entry did not stop the station");
        }
        catch (IOException error) when (error == failure) { }
        Check(events == 0, "failed submission published a debug step");
        Console.WriteLine("Failed run identity persistence cancels the ticket before the first debug step");
    }

    private static async Task FailedVerification(string root)
    {
        using var instance = new RunnerInstance(Path.Combine(root, "queue"));
        var ledger = new RunnerLedger(instance);
        string path = RunPackage.Publish(root, Project() with { Operator = OperatorPlan.Default with { Unique = true } });
        var package = RunPackage.Open(path, out var bytes).WithStations(Profile() with
            { Mode = StationMode.Independent, MaxParallel = 1 });
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        Guid first = default;
        var task = Task.Run(() => ledger.Execute(Guid.NewGuid(), package, bytes, [new("S01","ONE")], [], default,
            admitted:id => first = id, verifying:() =>
            {
                checking.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            }));
        await checking.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var next = ledger.Execute(Guid.NewGuid(), package, bytes, [new("S02","TWO")], [], default);
        Check(!next.IsCompleted, "verification must hold the execution slot");
        var index = await new RunArchive(instance.Storage).SearchAsync("");
        Check(index.Processing == 1 && index.Rows.Length == 0 && index.Unavailable == 0, "writer lock covers verification");
        File.Delete(Path.Combine(instance.Storage, first.ToString("N"), "stations.json"));
        release.Set();
        try { await task; throw new Exception("missing wiring accepted"); }
        catch (InvalidDataException) { }
        try { await next; throw new Exception("queued station ran after failed verification"); }
        catch (InvalidOperationException) { }
        var reserved = File.ReadAllText(Directory.GetFiles(Path.Combine(instance.Storage, "admissions")).Single());
        Check(ledger.Holds.ContainsKey(first) && !reserved.Contains("TWO") &&
            Directory.GetFiles(Path.Combine(instance.State, "pending")).Length == 1, "no extra admission or serial reservation");
        Console.WriteLine("Verified archive barrier before independent slot release on missing evidence");
    }

    private static void CrashRecovery(string root, string binary)
    {
        var data = Path.Combine(root, "crash");
        var program = Project();
        var package = RunPackage.Publish(root, program with
        {
            Operator = OperatorPlan.Default with { Unique = true, Review = true },
            Blocks = [new("hold", Ate.Visual.BlockKind.Wait, "等待", Value:5000), ..program.Blocks]
        });
        var info = new ProcessStartInfo(binary) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, ArgumentList = { "--session", data } };
        using var child = Process.Start(info)!;
        string folder;
        try
        {
            foreach (var command in new[] { JsonSerializer.Serialize(new { Action = "load", Path = package }),
                """{"Action":"scan","Serials":["a","b","c","d"]}""", """{"Action":"start"}""" })
            {
                child.StandardInput.WriteLine(command);
                string reply = child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)).Result!;
                Check(JsonSerializer.Deserialize<RunnerReply>(reply)!.Ok, "launch before forced exit");
            }
            Check(SpinWait.SpinUntil(() => Directory.Exists(data) &&
                Directory.EnumerateFiles(data,"store.id",SearchOption.AllDirectories).Any(), 10000), "wait for durable admission");
            folder = Directory.GetDirectories(data).Single(d => Guid.TryParse(Path.GetFileName(d), out _));
        }
        finally
        {
            if (!child.HasExited) child.Kill(true);
            child.WaitForExit();
        }
        using (var restored = new RunnerClient(data, binary))
        {
            restored.Request("status");
            restored.Load(package, expected:false);
            var state = JsonSerializer.Deserialize<JsonElement>(Manage(binary, data, "status"));
            Check(state.GetProperty("Holds").EnumerateObject().Count() == 1, "incomplete execution must block");
            Manage(binary, data, "interrupt", Path.GetFileName(folder), "确认进程已结束，原记录已保留");
        }
        using var reopened = new RunnerClient(data, binary);
        reopened.Load(package);
        Check(!File.Exists(Path.Combine(folder, "review.json")) && Directory.Exists(Path.Combine(data,"admissions")),
            "no forged review or release of serials");
        Console.WriteLine("Interrupted process, locked recovery, and local disposition without synthetic receipt passed");
    }
}
