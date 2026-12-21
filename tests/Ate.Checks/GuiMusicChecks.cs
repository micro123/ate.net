using System.Text.Json;
using Ate.Components;
using Ate.GuiAutomation.Runtime;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation.Client;
using System.Net;
using SimpleSharp.TestEngine;

internal static partial class GuiHostChecks
{
    internal static async Task PickPreview(string root, string assembly, bool tree, bool zoom, bool verifyMusicPick = false)
    {
        int pid = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        var output = await RunAutomationTarget(assembly,
            zoom ? [] : ["--demo", "--gui-automation-window", "--data", Path.Combine(root, "music-data")],
            async endpoint =>
            {
                await using var client = await AutomationClient.ConnectAsync(IPEndPoint.Parse(endpoint[6..]), token);
                if (client.Application.Id != (zoom ? "simplesharp" : "org.musicnet.Player") ||
                    client.Application.ProcessId != pid || client.Application.Backend == (uint)BackendKind.Offscreen)
                    throw new InvalidOperationException("Unexpected preview process.");
                string title = zoom ? "SimpleSharp.Gui — Zoom Button" : "music.net";
                var window = (await client.ListWindowsAsync(token)).Single(w => w.Title == title && w is { Kind: 0, InputBlocked: false });
                if (tree || !client.SupportsPick)
                {
                    if (zoom || verifyMusicPick) throw new InvalidOperationException("The target must support Pick for this check.");
                    await foreach (var path in GuiElementPicker.ChoicesAsync(client, window.Id, token))
                        Console.WriteLine("TREE " + JsonSerializer.Serialize(path));
                    return;
                }
                AutomationLocatorStep[] query = [new(LocatorRelation.Descendant, "TextBox", "music.search.query", true)];
                var search = verifyMusicPick ? await client.ReadStateAsync(window.Id, query, token) : null;
                if (verifyMusicPick && search is not { Visible: true }) throw new InvalidOperationException("Missing demo search box.");
                var picked = await GuiElementPicker.PickAsync(client, window.Id, () =>
                {
                    Console.WriteLine("READY");
                    Console.Out.Flush();
                    if (verifyMusicPick) PanelChecks.Gesture(pid, window, search!.Bounds, query[0].Selector);
                }, token);
                if (verifyMusicPick && (picked == null || !picked.SequenceEqual(query) ||
                    (await client.ReadStateAsync(window.Id, query, token))?.Text != search!.Text))
                    throw new InvalidOperationException("The picker must return the search box without changing the query.");
                if (zoom && picked is not [{ ByAutomationId: true, Selector: "zoom.toggle", Type: "Button" }])
                    throw new InvalidOperationException("Expected the ZoomButton toggle.");
                if (picked != null) Console.WriteLine("PICK " + JsonSerializer.Serialize(picked));
            }, zoomEndpoint: zoom, closeWindow: OperatingSystem.IsWindows(), started: id => pid = id);
        if (zoom && output.Contains("click #", StringComparison.Ordinal))
            throw new InvalidOperationException("Pick leaked a business click.");
    }

    internal static async Task RunMusic(string root, string assembly, string preview, bool showWindow, bool planFromInput)
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Gui", "MusicSearch", "music-search.testplan.json");
        byte[] plan = planFromInput ? ReadPlanInput() : File.ReadAllBytes(fixture);
        string guiRoot = Path.Combine(root, "music-target");
        string approvals = Path.Combine(guiRoot, "approvals");
        Directory.CreateDirectory(approvals);
        Directory.CreateDirectory(Path.Combine(guiRoot, "state"));
        string automationMode = showWindow ? "--gui-automation-window" : "--gui-automation";
        await RunAutomationTarget(assembly, ["--demo", automationMode, "--data", Path.Combine(root, "music-data")], async endpoint =>
        {
            var runtime = new EntryPoint(FixtureIdentity(), guiRoot, isolated:true);
            var target = await InitializeFixture(runtime, guiRoot, new("music", Guid.NewGuid(), null, Environment.MachineName,
                "app", "org.musicnet.Player", endpoint, 1, false, false, true, 0, "music.net"));
            string package = Path.Combine(guiRoot, "music-search.atepkg");
            var draft = runtime.Pack(plan, "music-demo", target.Id, package);
            var approval = JsonSerializer.Deserialize<GuiApproval>(draft, GuiConfiguration.Json)!;
            File.WriteAllText(Path.Combine(approvals, approval.PackageId + ".json"), draft);

            if (showWindow)
            {
                Console.WriteLine("music.net demo is open. The search starts in two seconds.");
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
            var result = await runtime.RunAsync(new(File.ReadAllBytes(package), target.Id, "MUSIC-DEMO"), CancellationToken.None);
            using var journal = new GuiTargetJournal(guiRoot, target, isolated:true);
            if (journal.Current.Stage != "Clean" || journal.Current.Batch != result.BatchId || journal.Current.Run is not { } runId)
                throw new InvalidOperationException("music.net did not retire its original GUI run ticket.");
            if (showWindow && journal.Current.Attachment is null or { Backend: (uint)BackendKind.Offscreen })
                throw new InvalidOperationException("The music.net demonstration requires a native window.");
            await using var data = new TestDataStore(journal.Store);
            var history = TestHistory.Open(data, runId);
            var screenshot = data.Manifest(runId).Artifacts.SingleOrDefault(a =>
                a.Descriptor.Kind == TestDataKind.Screenshot && a.State == TestArtifactState.Committed);
            if (result.ExitCode != 0 || history.Verdict != TestVerdict.Pass || !history.EvidenceComplete || screenshot == null)
            {
                foreach (var step in history.Steps) Console.Error.WriteLine($"{step.Invocation.StepPath}: {step.State}/{step.Verdict}");
                throw new InvalidOperationException($"music.net search result: {result.State}/{result.Verdict}/{result.EvidenceComplete}/{result.ExitCode}");
            }
            using var capture = data.OpenArtifact(screenshot.ArtifactId);
            string temporaryPreview = Path.Combine(root, "music-search.png");
            await using (var output = File.Create(temporaryPreview))
                await capture.Stream.CopyToAsync(output);
            File.Move(temporaryPreview, preview, overwrite: true);
            if (planFromInput) Console.WriteLine("PREVIEW-SHA256 " + screenshot.Sha256);
            if (showWindow)
            {
                Console.WriteLine("Search passed. The result remains visible for 15 seconds.");
                await Task.Delay(TimeSpan.FromSeconds(15));
            }
        }, closeWindow: showWindow && OperatingSystem.IsWindows());
        Console.WriteLine("music.net demo search passed with committed screenshot and verified original ticket");
    }

    private static byte[] ReadPlanInput()
    {
        if (!Console.IsInputRedirected) throw new InvalidOperationException("A redirected GUI test plan is required.");
        using var input = Console.OpenStandardInput();
        const int maximum = 1024 * 1024;
        var bytes = new byte[maximum + 1];
        int size = input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (size is < 1 or > maximum) throw new InvalidDataException("The GUI test plan size is invalid.");
        return bytes[..size];
    }

    internal static void RemoveMusicRunDirectory(string path)
    {
        // Windows can retain SQLite's mapped shared-memory file briefly after the player exits.
        var until = Environment.TickCount64 + 5000;
        while (Directory.Exists(path))
        {
            try { Directory.Delete(path, recursive: true); }
            catch (IOException error) when ((error.HResult & 0xffff) == 32 && Environment.TickCount64 < until)
            { Thread.Sleep(100); }
        }
    }
}
