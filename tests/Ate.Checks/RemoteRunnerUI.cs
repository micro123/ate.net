using Ate;
using Ate.Remote;
using Ate.Runner;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class StationChecks
{
    private static void Picture(TestSession ui, string output, string[] args, string name)
    {
        if (!args.Contains("--capture")) return;
        ui.WaitForIdle();
        var size = ui.Window.PixelSize;
        using var file = File.Create(Path.Combine(output, name + ".png"));
        PngImage.Write(file, (int)size.Width, (int)size.Height, ui.Screenshot());
    }

    private static T Pump<T>(TestSession ui, Task<T> task)
    {
        Until(ui, () => task.IsCompleted, () => "remote call timed out " + task.Status);
        return task.GetAwaiter().GetResult();
    }

    public static void RemoteRunnerUI(string root, string output, string[] args)
    {
        var source = RunPackage.Publish(root, VisualExamples.LoadSweep());
        var package = RunPackage.Open(source);
        using var instance = new RunnerInstance(Path.Combine(root, "runner-ui"));
        RunnerHost host = null!;
        RunnerWindow view = null!;
        using var ui = TestSession.Start("Runner Remote", () =>
        {
            var dispatcher = Application.Current!.Dispatcher;
            host = new(instance, action => dispatcher.TryPost(action), null, "desktop", source);
            view = new(new RunnerModel(host.Bench));
            return view.Root;
        }, 800,480,backend:BackendKind.Offscreen,initialize:app => app.Theme = RunnerTheme.Value);
        using var lifetime = host;
        using var bindings = new RunnerBindings(ui.Window,view,host);
        var entry = view.Find<Button>("RemoteKey");
        Click(ui,entry);
        var panel = (RemotePanel)view.Find<Border>("RemoteHost").Child!;
        Check(host.Access.Endpoint == null && panel.ListenStatus.Text.Contains("已关闭") &&
            panel.InterfacePick.SelectedIndex >= 0, "default UI off and loopback available " + panel.Notice.Text);
        int port = OpenPort();
        panel.PortInput.Text = "0";
        Click(ui,panel.ListenKey);
        Check(host.Access.Endpoint == null && panel.Notice.Text.Contains("端口"), "invalid listen port");
        panel.PortInput.Text = port.ToString();
        Click(ui,panel.ListenKey);
        Check(host.Access.Endpoint?.Port == port && host.Access.Endpoint.Address.ToString() == "127.0.0.1",
            "bind loopback " + panel.Notice.Text);
        Click(ui,panel.AllowVersions);
        Click(ui,panel.AllowArchive);
        using var client = Pump(ui, RemoteClient.Connect("127.0.0.1",port));
        Check(client.Welcome is { Mode:"desktop", Snapshot:{ AllowActivate:true,AllowHistory:true } },
            "permissions visible on hello");
        Picture(ui,output,args,"remote-runner-compact");
        Click(ui,panel.ReturnKey);
        Click(ui,view.Find<Button>("SettingsKey"));
        var settings = (Ate.Controls.StationEditor)view.Find<Border>("StationSettings").Child!;
        Check(Pump(ui,Snapshot(client)) is { CanAcquire:false, BlockedBy:"RunnerBusy" }, "configuration blocks remote");
        Click(ui,settings.CancelKey);
        Click(ui,entry);
        var release = Pump(ui,client.Upload(File.ReadAllBytes(source),package.FormatName));
        var lease = Pump(ui,Take(client,Pump(ui,Snapshot(client))));
        var session = Pump(ui,client.Call<DebugState>("StartDebug",new DebugPlan(lease.LeaseEpoch,lease.Revision,
            null,release.PackageId,"D",[],[],true)));
        Until(ui,() => host.Access.ActiveDebug?.Pause != null, () => panel.SessionStatus.Text);
        Check(!panel.PromoteKey.IsEnabled && !bindings.Input("A").IsEffectivelyEnabled && panel.HaltKey.IsEnabled,
            "remote control excludes local input");
        ui.Window.RequestResize(1080,680);
        Picture(ui,output,args,"remote-runner");
        Click(ui,panel.ReturnKey);
        Check(!bindings.Input("A").IsEffectivelyEnabled && !view.Find<Button>("StartKey").IsEnabled, "serial interlock");
        Click(ui,view.Find<Button>("DebugStop"));
        Until(ui, () => host.Bench.LocalAllowed && host.Access.ActiveDebug == null, () => "local stop");
        Check(Pump(ui,Snapshot(client)).Debug is { Phase:"cancelled" } stopped &&
            stopped.DebugId == session.DebugId && bindings.Input("A").IsEffectivelyEnabled, "local stop terminal");
        Click(ui,entry);
        Click(ui,panel.ListenKey);
        Until(ui,() => !client.Connected, () => "disconnect");
        Check(host.Access.Endpoint == null && !panel.AllowArchive.IsChecked && !panel.AllowVersions.IsChecked,
            "all grants reset");
        ui.Window.RequestResize(800,480);
        Click(ui,panel.ReturnKey);
        Picture(ui,output,args,"remote-runner-console");
        Console.WriteLine("Desktop Runner offscreen opt-in, scoped grants, control interlock, local stop and close passed");
    }
}
