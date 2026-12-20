using Ate;
using Ate.Components;
using Ate.Runner;
using Ate.GuiAutomation.Runtime;
using System.Diagnostics;
using System.Text.Json;
using SimpleSharp.TestEngine;

internal static partial class GuiHostChecks
{
    internal static async Task Run(string root)
    {
        Directory.CreateDirectory(root);
        var component = new GuiAutomationHost(root, "Ate.Runner.Headless");
        var guiPath = Path.Combine(root, "diagnostics.atepkg");
        File.WriteAllText(guiPath, """{"Format":"ATE.NET/Gui/1"}""");
        Expect<GuiPackageUnsupportedException>(() => RunPackage.Open(guiPath));
        await Expect<InvalidOperationException>(RunnerCommand.RunGui(["--run-gui", guiPath, "target", "SERIAL"], component),
            "安装 GUI 自动化组件");

        var oldRoot = Path.Combine(root, "legacy-runner");
        if (await RunnerCommand.Run(["--run", guiPath, oldRoot, "SERIAL"]) != 2 || Directory.Exists(oldRoot))
            throw new InvalidOperationException("The legacy CLI reached ordinary batch admission with a GUI package.");

        File.WriteAllText(guiPath, """{"Format":"ATE.NET/Gui/1","Format":"ATE.NET/Simulation/1"}""");
        Expect<InvalidDataException>(() => RunPackage.Open(guiPath));
        await Expect<InvalidDataException>(RunnerCommand.RunGui(["--run-gui", guiPath, "target", "SERIAL"], component), "重复");

        File.WriteAllText(guiPath, """{"Format":"ATE.NET/Gui/1"}""");
        File.WriteAllText(Path.Combine(root, "gui-automation.install.json"), "{}");
        var broken = new GuiAutomationHost(root, "Ate.Runner.Headless");
        await Expect<InvalidOperationException>(RunnerCommand.RunGui(["--run-gui", guiPath, "target", "SERIAL"], broken),
            "组件无法加载");
        if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Ate.GuiAutomation.Runtime"))
            throw new InvalidOperationException("The host loaded an invalid component.");

        await CheckSubmission(Path.Combine(root, "submission"));
        CheckJournal(Path.Combine(root, "journal"));
        Console.WriteLine("GUI package routing, target journal and station submission passed");
    }

    internal static async Task RunZoomButton(string root, string zoomAssembly)
    {
        string guiRoot = Path.Combine(root, "target");
        Directory.CreateDirectory(Path.Combine(guiRoot, "state"));
        string approvals = Path.Combine(guiRoot, "approvals");
        Directory.CreateDirectory(approvals);
        var output = await RunAutomationTarget(zoomAssembly, ["--backend=offscreen", "--graphics=none"],
            endpoint => VerifyZoomRuns(guiRoot, approvals, endpoint), zoomEndpoint: true);
        if (output.Split('\n').Count(line => line.StartsWith("click #", StringComparison.Ordinal)) != 2)
            throw new InvalidOperationException("ZoomButton did not receive exactly the two intended clicks.");
        Console.WriteLine("ZoomButton package approval, Pass (0), Fail (1), missing control (3), and persistent identity rejection passed");
    }

    private static async Task<string> RunAutomationTarget(string assembly, string[] arguments, Func<string, Task> run,
        bool zoomEndpoint = false, bool closeWindow = false, Action<int>? started = null)
    {
        var path = Path.GetFullPath(assembly);
        if (!File.Exists(path)) throw new FileNotFoundException("Build the GUI target and pass the path to its managed assembly.");
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        info.ArgumentList.Add(path);
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        if (zoomEndpoint) info.Environment["SIMPLESHARP_AUTOMATION_ENDPOINT"] = "127.0.0.1:0";
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Unable to start the GUI target.");
        var diagnostics = process.StandardError.ReadToEndAsync();
        Task<string>? output = null;
        try
        {
            started?.Invoke(process.Id);
            var endpoint = await ReadEndpoint(process.StandardOutput).ConfigureAwait(false);
            output = process.StandardOutput.ReadToEndAsync();
            await run(endpoint).ConfigureAwait(false);
        }
        catch when (process.HasExited)
        {
            var detail = await diagnostics.ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(detail)) Console.Error.WriteLine(detail);
            throw;
        }
        finally
        {
            if (closeWindow && !process.HasExited && process.CloseMainWindow())
            {
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        return await output!.ConfigureAwait(false);
    }

    private static async Task VerifyZoomRuns(string guiRoot, string approvals, string endpoint)
    {
        var target = new GuiTarget("zoom", Guid.NewGuid(), null, Environment.MachineName, "app", "simplesharp",
            endpoint, 1, false, false, true, 0, null);
        string targetFile = Path.Combine(guiRoot, "targets.json");
        var identity = FixtureIdentity();
        var runtime = new EntryPoint(identity, guiRoot, isolated:true);
        target = await InitializeFixture(runtime, guiRoot, target);
        var grant = new GuiPreview(Guid.NewGuid(),GuiConfiguration.TargetDigest(target),DateTimeOffset.UtcNow.AddMinutes(5),"Inspect");
        File.WriteAllBytes(Path.Combine(approvals,"zoom.preview.json"),JsonSerializer.SerializeToUtf8Bytes(grant,GuiConfiguration.Json));
        if (await runtime.PreviewAsync("zoom",default) < 1) throw new InvalidOperationException("Empty GUI preview");
        using (var preview = new GuiTargetJournal(guiRoot,target,isolated:true))
            if (preview.Current is not { Stage:"Clean",Run:null,Preview.Retired:true })
                throw new InvalidOperationException("Preview must retire without an engine ticket.");

        await Execute("pass", ZoomPlan(expected: true, includeEvidence: true), 0, TestRunState.Completed, TestVerdict.Pass);
        await Execute("fail", ZoomPlan(expected: true), 1, TestRunState.Completed, TestVerdict.Fail);
        await Execute("missing", ZoomPlan(expected: false, clickTarget: "absent"), 3, TestRunState.Error, TestVerdict.Indeterminate);
        await runtime.PreviewAsync("zoom",default);
        using (var preview = new GuiTargetJournal(guiRoot,target,isolated:true))
            if (preview.Current is not { Stage:"Clean",Run:not null,Preview.Retired:true,Completion.ExitCode:3,
                Completion.IncompleteCalls.Length:>0 }) throw new InvalidOperationException("Lost incomplete execution receipt.");

        var request = new GuiRunRequest(File.ReadAllBytes(Path.Combine(guiRoot, "pass.atepkg")), "zoom", "GUI-identity");
        File.WriteAllBytes(targetFile, JsonSerializer.SerializeToUtf8Bytes(new[] { target with { Application = "validation.mismatch" } }, GuiConfiguration.Json));
        await Expect<InvalidDataException>(runtime.RunAsync(request, default), "审批");
        File.WriteAllBytes(targetFile, JsonSerializer.SerializeToUtf8Bytes(new[] { target }, GuiConfiguration.Json));
        var restarted = new EntryPoint(identity, guiRoot, isolated:true);
        var recovery = await restarted.InspectRecoveryAsync("zoom", default);
        if (!recovery.StartsWith("zoom Clean ", StringComparison.Ordinal))
            throw new InvalidOperationException("Changed target reached admission.");

        async Task Execute(string variant, TestPlanDefinition plan, int exitCode, TestRunState state, TestVerdict verdict)
        {
            string package = Path.Combine(guiRoot, variant + ".atepkg");
            var draft = runtime.Pack(TestPlanJson.Save(plan), "zoom-project", "zoom", package);
            var approval = JsonSerializer.Deserialize<GuiApproval>(draft, GuiConfiguration.Json)!;
            var request = new GuiRunRequest(File.ReadAllBytes(package), "zoom", "GUI-" + variant);
            if (variant == "pass")
                await Expect<InvalidOperationException>(runtime.RunAsync(request, default), "无法核验");
            File.WriteAllText(Path.Combine(approvals, approval.PackageId + ".json"), draft);
            var result = await runtime.RunAsync(request with { PreviewFirst = variant == "fail" }, CancellationToken.None);
            if (result.ExitCode != exitCode || result.State != state || result.Verdict != verdict || result.EvidenceComplete != (exitCode != 3))
                throw new InvalidOperationException($"ZoomButton {variant}: {result.State}/{result.Verdict}/{result.EvidenceComplete}/{result.ExitCode}");
            using var journal = new GuiTargetJournal(guiRoot, target, isolated:true);
            if (journal.Current.Stage != "Clean" || journal.Current.Batch != result.BatchId || journal.Current.Run is not { } runId)
                throw new InvalidOperationException("ZoomButton GUI run did not close cleanly with its original ticket.");
            await using var data = new TestDataStore(journal.Store);
            var saved = TestHistory.Open(data, runId);
            if (saved.State != state || saved.Verdict != verdict || saved.CampaignId != result.BatchId ||
                !saved.Callbacks!.Any(callback => callback.Safety == TestCallbackSafety.SafeRetired))
                throw new InvalidOperationException("ZoomButton GUI history did not preserve the result and cleanup receipt.");
            if (variant == "pass" && !data.Manifest(runId).Artifacts.Any(a =>
                    a.Descriptor.Kind == TestDataKind.Screenshot && a.State == TestArtifactState.Committed))
                throw new InvalidOperationException("ZoomButton GUI capture did not produce committed evidence.");
        }
    }

    private static GuiComponentIdentity FixtureIdentity()
    {
        string[] files = ["Ate.GuiAutomation.Runtime.dll", "SimpleSharp.Gui.Automation.Protocol.dll",
            "SimpleSharp.Gui.Automation.Client.dll", "SimpleSharp.TestEngine.Gui.dll", "SimpleSharp.TestEngine.dll"];
        return new(files.ToDictionary(file => file,
            file => GuiConfiguration.Digest(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, file))), StringComparer.Ordinal));
    }

    private static async Task<GuiTarget> InitializeFixture(EntryPoint runtime, string root, GuiTarget target)
    {
        var file = Path.Combine(root, "targets.json");
        File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(new[] { target }, GuiConfiguration.Json));
        string store = await runtime.InitializeTargetAsync(target.Id, CancellationToken.None);
        target = GuiConfiguration.Target(root, target.Id);
        if (target.StoreId != store) throw new InvalidOperationException("GUI target enrollment did not persist.");
        target = target with { ExclusiveControlVerified = true, DurableStorageVerified = true };
        File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(new[] { target }, GuiConfiguration.Json));
        return target;
    }

    private static TestPlanDefinition ZoomPlan(bool expected, bool includeEvidence = false, string clickTarget = "zoom.toggle")
    {
        static TestBinding Literal(TestValue value) => new(TestBindingSource.Literal, value);
        static TestBinding Locator(string selector, string type = "Button", string by = "automationId") => Literal(TestValue.List([TestValue.Record([
            new KeyValuePair<string, TestValue>("relation", TestValue.String("descendant")),
            new KeyValuePair<string, TestValue>("type", TestValue.String(type)),
            new KeyValuePair<string, TestValue>("by", TestValue.String(by)),
            new KeyValuePair<string, TestValue>("selector", TestValue.String(selector))])]));
        static TestStepDefinition Action(string id, string type, Dictionary<string, TestBinding>? arguments = null) =>
            new() { Id = id, Kind = TestNodeKind.Action, TypeId = type, Arguments = arguments ?? new() };
        var locator = Locator("zoom.toggle");
        var assertExists = Action("exists", "gui.assert.exists", new()
        {
            ["locator"] = locator, ["expected"] = Literal(TestValue.Bool(true)), ["observeMs"] = Literal(TestValue.Numeric(1000))
        });
        var click = Action("click", "gui.control.click", new() { ["locator"] = Locator(clickTarget) });
        var assertToggled = Action("toggled", "gui.assert.bool", new()
        {
            ["locator"] = locator, ["field"] = Literal(TestValue.String("toggled")),
            ["expected"] = Literal(TestValue.Bool(expected))
        });
        List<TestStepDefinition> main = [assertExists, click, assertToggled];
        if (includeEvidence)
        {
            var editor = Locator("Editor", "TextBox", "name");
            var text = Literal(TestValue.String("示例"));
            main.Add(Action("focus", "gui.control.focus", new() { ["locator"] = editor }));
            main.Add(Action("commit", "gui.text.commit", new() { ["locator"] = editor, ["text"] = text }));
            main.Add(Action("text", "gui.assert.text", new() { ["locator"] = editor, ["expected"] = text }));
            main.Add(Action("capture", "gui.capture", new() { ["locator"] = locator }));
        }
        return new()
        {
            Id = "zoom-plan", Version = 1, Title = "ZoomButton GUI smoke", RetainResourcesForRun = true,
            Setup = new() { Id = "setup", Kind = TestNodeKind.Sequence, Children = [Action("attach", "gui.session.attach")] },
            Main = new() { Id = "main", Kind = TestNodeKind.Sequence, Children = main },
            Cleanup = new() { Id = "cleanup", Kind = TestNodeKind.Sequence, Children = [Action("cancel", "gui.input.cancel")] }
        };
    }

    private static async Task<string> ReadEndpoint(StreamReader output)
    {
        const string marker = "Automation listening on ";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var line = await output.ReadLineAsync(cancellation.Token).ConfigureAwait(false);
            if (line == null) throw new InvalidOperationException("The GUI target exited before automation started.");
            if (line.StartsWith(marker, StringComparison.Ordinal)) return GuiConfiguration.CanonicalEndpoint(line[marker.Length..]);
        }
    }

    private static void CheckJournal(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "state"));
        var target = new GuiTarget("target", Guid.NewGuid(), null, Environment.MachineName, "alias", "app", "tcp://127.0.0.1:1", 1, true, true, false, 0, null);
        string storeId;
        using (var journal = new GuiTargetJournal(root, target, initialize: true, isolated:true))
        {
            journal.Initialize(target.EnrollmentId);
            storeId = journal.Current.StoreId;
            var batch = Guid.NewGuid();
            var run = Guid.NewGuid();
            var store = new TestDataStore(journal.Store);
            try { store.RegisterRun(run); }
            finally { store.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            var approval = new GuiApproval("package", "project", "plan", 1, "content", 1, 1, new());
            journal.Begin(new(batch, "SERIAL", target, [1, 2, 3], approval));
            journal.Associate(run);
            journal.Connecting();
            journal.Attached(new("app", 1, 1, 1, 1));
            journal.Complete(new(TestRunState.Completed, TestVerdict.Pass, true));
        }
        var boundTarget = target with { StoreId = storeId };
        using (var reopened = new GuiTargetJournal(root, boundTarget, isolated:true))
        {
            if (reopened.Current.Stage != "Clean" || reopened.Current.Run == null || reopened.Current.Completion?.Verdict != TestVerdict.Pass)
                throw new InvalidOperationException("GUI target journal did not recover its clean receipt.");
        }
        var log = Path.Combine(root, "state", "target", "target.log");
        long priorLength = new FileInfo(log).Length;
        using (var journal = new GuiTargetJournal(root,boundTarget,isolated:true))
            journal.Begin(new(Guid.NewGuid(), "NEXT", boundTarget, [1], new("p","p","p",1,"",1,1,new())));
        using (var rollback = File.OpenWrite(log)) rollback.SetLength(priorLength);
        Expect<InvalidDataException>(() => { using var rejected = new GuiTargetJournal(root,boundTarget,isolated:true); });
        using (var file = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) file.WriteByte(0x7f);
        try { using var rejected = new GuiTargetJournal(root, boundTarget, isolated:true); }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException) { return; }
        throw new InvalidOperationException("GUI target journal accepted a truncated tail.");
    }


    private static async Task CheckSubmission(string root)
    {
        int calls = 0;
        var submission = new StationSubmission();
        var registry = new TestRegistry();
        registry.Register(new TestStepRegistration("probe", 1, [], [], () => new Probe(() => Interlocked.Increment(ref calls))));
        var plan = registry.Compile(new()
        {
            Id = "submission", Version = 1, Title = "Submission", Main = new() { Id = "probe", TypeId = "probe" }
        });
        await using var data = new TestDataStore(root);
        await using var host = new TestEngineHost(registry, data);
        host.ConfigureStation(new("gui", []));
        var options = new TestRunOptions(Purpose: TestRunPurpose.Diagnostic);
        var persisted = Guid.Empty;
        TestRun? published = null;
        var result = await submission.RunAsync(host, "gui", "VALID", plan, options,
            id => persisted = id, ticket =>
            {
                if (persisted != ticket.Id || Volatile.Read(ref calls) != 0) throw new InvalidOperationException("Run identity gate released early.");
                published = ticket;
            }, default).WaitAsync(TimeSpan.FromSeconds(10));
        if (result.State != TestRunState.Completed || published?.Id != result.StationRunId || calls != 1)
            throw new InvalidOperationException("Registered submission did not retire exactly once.");

        submission = new();
        persisted = Guid.Empty;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = await submission.RunAsync(host, "gui", "CANCELLED", plan, options,
            id => persisted = id, _ => throw new InvalidOperationException("Published cancelled ticket."), cancellation.Token);
        if (cancelled.State != TestRunState.Cancelled || persisted != cancelled.StationRunId || calls != 1)
            throw new InvalidOperationException("Accepted cancellation reached the first operation or dropped its ticket.");

        submission = new();
        await Expect<IOException>(submission.RunAsync(host, "gui", "DISK-ERROR", plan, options,
            _ => throw new IOException("Injected identity write failure."), _ => throw new Exception("Published unrecorded ticket."),
            default), "Injected identity write failure");
        if (calls != 1 || host.ActiveRuns().Count != 0) throw new InvalidOperationException("Unrecorded submission did not retire.");
    }

    private sealed class Probe(Action attach) : ITestStep
    {
        public Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            attach();
            return Task.FromResult(new TestStepOutput(new Dictionary<string, TestValue>(), TestVerdict.Pass));
        }
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static async Task Expect<T>(Task task, string message) where T : Exception
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (T error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name + " with " + message);
    }
}
