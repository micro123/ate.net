using Ate.Simulation;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;

internal static class DeviceWorkspaceChecks
{
    internal static void Run(string root, string[] args)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "source.atebench");
        DeviceWorkspace view = null!;
        using var session = TestSession.Start("ATE.NET Studio  |  设备与通信", () =>
        {
            view = new(Path.Combine(root, "data"), Application.Current!.Dispatcher, _ => path);
            return view.Content;
        }, args.Contains("--compact") ? 800 : 1160, args.Contains("--compact") ? 480 : 760,
            args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen,
            initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        string Status() => session.State(Locator.ByName("BenchStatus")).Text;
        void Click(string name)
        {
            session.WaitForIdle();
            session.Click(Locator.ByName(name));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (view.Busy && timer.Elapsed < TimeSpan.FromSeconds(15)) session.Pump(5);
            if (view.Busy) throw new TimeoutException(name);
            session.WaitForIdle();
        }
        var baseline = view.Snapshot();
        Click("SaveBench");
        if (!File.Exists(path)) throw new Exception(Status());
        var alternate = baseline with { Driver = "C#", Transport = "uart", Station = "B", Tolerance = 0.001, Port = 5025, Baud = 9600 };
        view.Load(alternate);
        if (view.Snapshot() != alternate) throw new Exception("Transport settings not retained.");
        Click("RunBench");
        if (!Status().Contains("超出容差")) throw new Exception(Status());
        Click("OpenBench");
        if (view.Snapshot() != baseline) throw new Exception("Saved settings were not restored.");
        Click("ConnectBench");
        if (!Status().Contains("连接验证通过")) throw new Exception(Status());
        Click("RunBench");
        if (!Status().StartsWith("通过") || !session.State(Locator.ByName("BenchTrace")).Text.Contains("关闭输出"))
            throw new Exception(Status() + " " + session.State(Locator.ByName("BenchTrace")).Text);
        if (!File.Exists(view.LastReport) ||
            !File.ReadAllText(Path.Combine(Path.GetDirectoryName(view.LastReport)!, "result.json")).Contains("communication-trace"))
            throw new Exception("Missing trace in delivered report.");
        if (args.Contains("--preview"))
        {
            using var file = new MemoryStream();
            var pixels = session.Window.PixelSize;
            PngImage.Write(file, (int)pixels.Width, (int)pixels.Height, session.Screenshot());
            Console.WriteLine("PNG=" + Convert.ToBase64String(file.ToArray()));
        }
        view.Load(baseline with { Source = "module.exports = {};" });
        Click("ConnectBench");
        if (!Status().Contains("未完成")) throw new Exception("Missing driver methods accepted.");
        Click("ResetDriver");
        if (view.Snapshot().Source != baseline.Source) throw new Exception("Template restore failed.");
        Click("ResetDriver");
        if (view.Snapshot().Source != "module.exports = {};") throw new Exception("Template undo failed.");
        foreach (var invalid in new[] { baseline with { TimeoutMs = -1 }, baseline with { Transport = "remote" },
            baseline with { Voltage = 31 }, baseline with { Port = 65536 } })
        {
            try { invalid.Validate(); throw new Exception("Invalid settings accepted."); }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("Device workspace · configuration round trip, connect, script, C#, tolerance, trace and validation passed.");
    }
}
