using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Ate.Components;
using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate.Runner;

internal static class RunnerCommand
{
    internal static async Task<int> Run(string[] args, Func<RunnerInstance, StationProfile?, string?, int>? desktop = null)
    {
        if (args is ["--script-worker"]) return ScriptWorker.Serve();
        if (args is ["--managed-worker"]) return await ManagedWorker.Serve();
        Simulation.SimulationRuntime.Install(runner: true);
        // The parent and a windowless child can have different Windows code pages.
        // Give redirected streams a fixed encoding without changing the shared console.
        if (Console.IsOutputRedirected)
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
        if (Console.IsErrorRedirected)
            Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
        try
        {
            if (args is ["--deliver-json",var store,var batchId,var runId,var resultFolder])
            {
                var receipt=await new ResultDelivery(store).SendAsync(new(Guid.Parse(batchId),Guid.Parse(runId)),
                    new JsonDestination(resultFolder));
                Console.WriteLine(JsonSerializer.Serialize(receipt));
                return 0;
            }
            if (args is ["--capabilities",var inspectPath])
            {
                using var inspected=RunPackage.Open(inspectPath);
                var items=ProgramCapabilities.Inspect(inspected.Visual??throw new InvalidDataException("需要可视化运行包"));
                Console.WriteLine(JsonSerializer.Serialize(items));
                return items.All(i=>i.Available)?0:1;
            }
            if (args is ["--domains"]) return DomainCatalog.ListCommand();
            if (args is ["--resource-holds",var location])
            {
                using var locked=new RunnerInstance(location);
                Console.WriteLine(JsonSerializer.Serialize(Visual.ResourceIntent.Pending(locked.Storage)));
                return 0;
            }
            if (args is ["--review-resource",var directoryName,var generation,var reason])
            {
                using var locked=new RunnerInstance(directoryName);
                Visual.ResourceIntent.Pending(locked.Storage).Single(h=>h.Generation==Guid.Parse(generation)).Review(locked.Storage,reason);
                return 0;
            }
            if (args is ["--device-extensions", ..]) return Extensions.DeviceCommands.Run(args[1..]);
            if (args is ["--run-gui" or "--gui-preview" or "--gui-recover" or "--gui-initialize" or "--gui-pack", ..])
                return await RunGui(args, GuiAutomationHost.Current);
            if (args is ["--manage", var root, _, ..]) return await LocalControl.Send(root, args[2..]);
            StationProfile? profile = null;
            if (args is ["--stations", var path, ..])
            {
                profile = StationProfile.Read(path);
                args = args[2..];
            }
            if (args is ["--run", var package, var folder, _, ..])
            {
                var plan = RunPackage.Open(package, out var bytes);
                using var owner = new RunnerInstance(folder);
                return await RunOnce(owner, profile, plan, bytes, args);
            }
            string? bind = null;
            int port = 0;
            if (args is ["--remote-debug", var address, var service, ..])
            {
                if (!int.TryParse(service, out port)) throw new ArgumentException("无效端口。");
                args = args[3..];
                if (args is not ["--session" or "--service", _])
                    throw new ArgumentException("远程启动参数仅用于本机会话或无界面服务。");
                bind = address;
            }
            if (args is ["--session" or "--service", var destination])
            {
                using var owner = new RunnerInstance(destination);
                return await Foreground(owner, profile, args[0] == "--session", bind, port);
            }
            var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Ate.Net", "Runner", "Simulation");
            if (args is ["--data-root", var directory, ..])
            {
                storage = directory;
                args = args[2..];
            }
            if (desktop == null || args.Length > 1 || args.FirstOrDefault()?.StartsWith("--") == true)
                throw new ArgumentException("用法: [--stations <file>] --session|--service <data> / --run <package> <data> <serials...> / --manage <data> status|exit");
            using var instance = new RunnerInstance(storage);
            return desktop(instance, profile, args.FirstOrDefault());
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
    }

    internal static async Task<int> RunGui(string[] args, GuiAutomationHost host)
    {
        using var cancellation = new CancellationTokenSource();
        void Cancel(object? _, ConsoleCancelEventArgs eventArgs) { eventArgs.Cancel = true; cancellation.Cancel(); }
        Console.CancelKeyPress += Cancel;
        using var terminate = OperatingSystem.IsWindows() ? null :
            System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM,
                context => { context.Cancel = true; cancellation.Cancel(); });
        try
        {
            if (args is ["--gui-preview", var previewTarget] && !string.IsNullOrWhiteSpace(previewTarget))
            {
                Console.WriteLine(await host.Runtime.PreviewAsync(previewTarget,cancellation.Token));
                return 0;
            }
            if (args is ["--gui-recover", var recoveryTarget] && !string.IsNullOrWhiteSpace(recoveryTarget))
            {
                Console.WriteLine(await host.Runtime.InspectRecoveryAsync(recoveryTarget, cancellation.Token));
                return 0;
            }
            if (args is ["--gui-initialize", var newTarget] && !string.IsNullOrWhiteSpace(newTarget))
            {
                Console.WriteLine(await host.Runtime.InitializeTargetAsync(newTarget, cancellation.Token));
                return 0;
            }
            if (args is ["--gui-pack", var plan, var project, var packageTarget, var destination])
            {
                var source = RunPackage.ReadSnapshot(plan, 1024 * 1024, cancellation.Token);
                Console.WriteLine(host.Runtime.Pack(source, project, packageTarget, destination));
                return 0;
            }
            bool previewFirst = args is ["--run-gui",_,_,_,"--preview-first"];
            if (previewFirst) args = args[..4];
            if (args is not ["--run-gui", var package, var target, var serial] ||
                string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(serial))
                throw new ArgumentException("用法：--run-gui <package> <target-id> <serial> 或 --gui-recover <target-id>");

            var bytes = RunPackage.ReadSnapshot(package, PackageFormat.GuiMaximumBytes, cancellation.Token);
            using (var json = JsonDocument.Parse(bytes))
                if (PackageFormat.Read(json.RootElement) != PackageFormat.Gui)
                    throw new InvalidDataException("此入口仅接受 GUI 运行包。");
            var result = await host.Runtime.RunAsync(new(bytes, target, serial) { PreviewFirst=previewFirst }, cancellation.Token);
            Console.WriteLine(result.BatchId.ToString("D"));
            return result.ExitCode;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    private static async Task<int> Foreground(RunnerInstance owner, StationProfile? profile, bool session, string? bind, int port)
    {
        using var queue = new BlockingCollection<Action>();
        var worker = Task.Factory.StartNew(() =>
        {
            foreach (var action in queue.GetConsumingEnumerable()) action();
        }, TaskCreationOptions.LongRunning);
        try
        {
            using var host = new RunnerHost(owner, queue.Add, profile, session ? "session" : "headless");
            void Cancel(object? _, ConsoleCancelEventArgs evt) { evt.Cancel = true; host.RequestExit(); }
            Console.CancelKeyPress += Cancel;
            using var terminate = OperatingSystem.IsWindows() ? null :
                System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM,
                    context => { context.Cancel = true; host.RequestExit(); });
            try
            {
                if (bind != null)
                {
                    try { await host.Bench.Invoke(() => { host.Access.Enable(bind, port); return true; }); }
                    catch (Exception e) { Console.Error.WriteLine("远程未开启。 " + e.Message); }
                }
                if (session) await new OperatorSession(host).Run(host.Shutdown);
                else
                {
                    Console.Error.WriteLine("ATE.NET Runner · " + owner.Id);
                    await host.Shutdown;
                }
            }
            finally
            {
                Console.CancelKeyPress -= Cancel;
                var pending = await host.Bench.Invoke(() => { host.StopAll(); return host.Pending; });
                await pending;
            }
            return 0;
        }
        finally { queue.CompleteAdding(); await worker; }
    }

    private static async Task<int> RunOnce(RunnerInstance instance, StationProfile? profile, RunPackage plan, byte[] bytes, string[] args)
    {
        var ledger = new RunnerLedger(instance);
        await ledger.Recover(new RunnerBench(action => action(), instance.Storage, ledger));
        if (ledger.HasPending || ledger.Blocked) throw new InvalidOperationException("存在未交接批次，请使用本机操作台复核。");
        if (profile != null) plan = plan.WithStations(profile);
        using var environment=plan;
        PackageLibrary.CheckRuntime(plan);
        if (plan.Operation.Review || plan.Operation.Checks.Length != 0)
            throw new InvalidOperationException("需要逐项确认或结果签收，请使用窗口或 --session。");
        StationInput[] inputs;
        if (plan.Stations.Independent)
        {
            if (args[3..] is not ["--station", var station, var serial])
                throw new ArgumentException("独立模式请使用 --station <工位> <编号>。");
            inputs = [new(station, serial)];
        }
        else
        {
            if (args.Length - 3 != plan.Stations.Ids.Length || args[3] == "--station")
                throw new ArgumentException($"整批模式需要 {plan.Stations.Ids.Length} 个编号。");
            inputs = args[3..].Select((serial,i) => new StationInput(plan.Stations.Ids[i], serial)).ToArray();
        }
        var batch = await ledger.Execute(Guid.NewGuid(), plan, bytes, inputs, [], default);
        ledger.Handoff(batch.Id);
        Console.WriteLine(batch.Directory);
        if (batch.DataFile is { Saved:false } failed) Console.Error.WriteLine(failed.Message);
        if (batch.Results.Any(r => r.State != TestRunState.Completed || !r.EvidenceComplete ||
            r.Verdict is not (TestVerdict.Pass or TestVerdict.Fail))) return 3;
        return batch.Results.Any(r => r.Verdict == TestVerdict.Fail) ? 1 : 0;
    }
}
