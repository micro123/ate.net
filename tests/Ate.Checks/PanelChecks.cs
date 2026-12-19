using System.Diagnostics;
using System.Text.Json;
using Ate;
using Ate.Components;
using Ate.GuiAutomation.Runtime;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.Gui.Automation.Client;
using SimpleSharp.Gui.Automation.Protocol;
using SimpleSharp.TestEngine;

internal static partial class PanelChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    internal static PanelInstallation Fixture(string directory)
    {
        var folder = Path.GetFullPath(directory);
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "gui-automation.install.json")));
        var pin = json.RootElement;
        return PanelInstallation.Open(folder, pin.GetProperty("Host").GetString()!, pin.GetProperty("ManifestDigest").GetString()!);
    }

    private static VisualProject Change(VisualProject project, string id, Func<Block,Block> change) =>
        project with { Blocks = project.Blocks.Select(b => b.Id == id ? change(b) : b).ToArray() };

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Accepted invalid GUI project or station profile");
    }

    internal static async Task Project(string root)
    {
        foreach (var status in new[] { AutomationStatus.NotFound, AutomationStatus.Ambiguous })
        {
            var receipt = new PanelSession.InputReceipt();
            Task MissingControl() => Task.FromException(new AutomationRequestException(status, "State"));
            try { await receipt.SendAsync(MissingControl); throw new Exception("missing rejection"); }
            catch (TestStepException) { Check(!receipt.Pending, "definite rejection before mutation"); }
            int sent = 0;
            Task Send() { sent++; return Task.CompletedTask; }
            try { await receipt.SendAsync(Send, MissingControl); throw new Exception("missing read failure"); }
            catch (AutomationRequestException) { Check(receipt.Pending, "missing control after commit must stay unconfirmed"); }
            try { await receipt.SendAsync(Send); throw new Exception("repeated the unconfirmed input"); }
            catch (InvalidOperationException) { Check(sent == 1, "no replay while pending"); }
        }
        var source = ModuleExample.Panel();
        var path = Path.Combine(root, "simulation.atevis");
        source.Save(path);
        var read = VisualProject.Read(path);
        var package = RunPackage.Open(RunPackage.Publish(root, read));
        Check(read.HasPanel && read.Digest() == source.Digest() && package.Digest == read.Digest() &&
            package.FormatName == "ATE.NET/Visual/4" && package.Stations.Ids is ["A"], "panel identity and single station");
        Check(Ate.Runner.PackageLibrary.Restriction(package) == "FormatUnsupported", "remote debug not available");
        Check(!System.Text.Encoding.UTF8.GetString(ModuleExample.Create().Bytes()).Contains("\"Panel\""),
            "older sources must not serialize a panel field");
        foreach (var profile in new StationProfile[] { new(["A", "B"], StationMode.Batch, 2, []),
            new(["B"], StationMode.Batch, 1, []), new(["A"], StationMode.Independent, 1, []) })
            Reject(() => package.WithStations(profile));
        Reject(() => VisualRun.Check(source with { Schema = 3 }));
        Reject(() => VisualRun.Check(source with { Blocks = [..source.Blocks.Skip(1)] }));
        Reject(() => VisualRun.Check(source with { Blocks = [PanelActions.Make("dup", PanelOperation.Launch), ..source.Blocks] }));
        Reject(() => VisualRun.Check(Change(source, "launch", b => b with { Disabled = true })));
        Reject(() => VisualRun.Check(Change(source, "target", b => b with { Panel = source.Blocks[0].Panel })));
        Reject(() => VisualRun.Check(Change(source, "enter", b => b with { Input = "", Value = 30.01 })));
        Reject(() => VisualRun.Check(Change(source, "enter", b => b with { Value = 1.0000001 })));
        Reject(() => VisualRun.Check(Change(source, "click", b => b with { Code = "open" })));
        Reject(() => VisualRun.Check(Change(source, "click", b => b with { Input = "target" })));
        Reject(() => VisualRun.Check(Change(source, "shown", b => b with { Unit = "A" })));
        Reject(() => VisualRun.Check(Change(source, "shown", b => b with { Panel = null })));
        foreach (var altered in new Func<PanelAction,PanelAction>[] { a => a with { Version = 0 },
            a => a with { Target = "external" }, a => a with { Control = "setpoint" },
            a => a with { Control = "voltage", Type = "TextBox" }, a => a with { TimeoutMs = 99 },
            a => a with { TimeoutMs = 30001 }, a => a with { Operation = (PanelOperation)42 } })
            Reject(() => VisualRun.Check(Change(source, "snapshot", b => b with { Panel = altered(b.Panel!) })));
        foreach (var kind in new[] { BlockKind.Group, BlockKind.Parallel, BlockKind.IfInside, BlockKind.Repeat })
            Reject(() => VisualRun.Check(source with
            {
                Blocks = [new("nested", kind, "容器", Value:1), source.Blocks[0] with { Parent="nested" }, ..source.Blocks.Skip(1)]
            }));
        Reject(() => VisualRun.Check(source with { Blocks = [..source.Blocks.Take(1),
            ..Enumerable.Range(0, 17).Select(i => PanelActions.Make("shot" + i, PanelOperation.Screenshot)), ..source.Blocks.Skip(1)] }));
        var storage = Path.Combine(root, "missing");
        bool admitted = false;
        async Task Missing(Func<Task> run)
        {
            try { await run(); }
            catch (InvalidOperationException e) when (e.Message.Contains("GUI 自动化组件")) { return; }
            throw new InvalidOperationException("Missing panel should fail before admission");
        }
        await Missing(() => package.RunAsync(storage, [new("A","LOCAL")], default, admitted:() => admitted = true));
        await Missing(() => VisualRun.Execute(storage, read, [new("A","LOCAL")], default));
        Check(!admitted && !Directory.Exists(storage), "no operation admitted or data created");
        Console.WriteLine("Visual/4 DC panel roundtrip, field and order checks, station restrictions and offline rejection passed.");
    }

    internal static async Task Target(string directory, string output, bool preview)
    {
        using var deadline = new CancellationTokenSource(20000);
        var token = deadline.Token;
        await using var child = new PanelProcess(Fixture(directory));
        await child.OpenAsync(token);
        using var target = Process.GetProcessById(child.ProcessId);
        var client = child.Client;
        var window = child.Window;
        var editor = PanelActions.Controls(PanelOperation.Enter).Single();
        var button = PanelActions.Controls(PanelOperation.Click).Single();
        if (preview)
        {
            var shot = await client.CaptureAsync(window, cancellationToken: token);
            await File.WriteAllBytesAsync(Path.Combine(output, "dc-panel-preview.png"), shot.Png.ToArray(), token);
            foreach (var node in await client.InspectAsync(window, token))
                if (node.Control.Properties.GetValueOrDefault("automation_id") is string { Length: > 0 } id)
                    Console.WriteLine($"{id} {node.Control.Type} {node.Control.Bounds} {node.Control.Visible}");
        }
        var path = PanelProcess.Locator(editor);
        await client.FocusAsync(window, path, token);
        await client.CommitToAsync(window, path, "5", cancellationToken:token);
        Check((await child.VisibleAsync(editor, token))?.Text == "5", "targeted input");
        await client.ClickAsync(window, PanelProcess.Locator(button), token);
        Check((await child.VisibleAsync(PanelActions.Controls(PanelOperation.Read)[0], token))?.Text == "5.012", "applied voltage");
        Check(await child.CloseAsync() && target.HasExited, "target did not retire");
        Console.WriteLine("DC panel window, private launch, targeted input, click and shutdown passed.");
        await LostOwner(directory);
    }

    internal static async Task Owner(string directory)
    {
        using var deadline = new CancellationTokenSource(10000);
        await using var child = new PanelProcess(Fixture(directory));
        await child.OpenAsync(deadline.Token);
        Console.WriteLine(child.ProcessId);
        Console.Out.Flush();
        await Task.Delay(20000);
    }

    private static async Task LostOwner(string directory)
    {
        var exe = Environment.ProcessPath!;
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(exe) == "dotnet") info.ArgumentList.Add(typeof(PanelChecks).Assembly.Location);
        info.ArgumentList.Add("--panel-owner");
        info.ArgumentList.Add(Path.GetFullPath(directory));
        using var owner = Process.Start(info)!;
        try
        {
            var pid = await owner.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            using var child = Process.GetProcessById(int.Parse(pid!));
            Check(!child.HasExited && !owner.HasExited, "missing fixture or test owner");
            owner.Kill();
            await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Console.WriteLine("Abnormal launcher exit retired the panel.");
        }
        finally { if (!owner.HasExited) { owner.Kill(); await owner.WaitForExitAsync(); } }
    }
}
