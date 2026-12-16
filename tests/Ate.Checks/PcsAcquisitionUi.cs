using System.Net;
using System.Net.Sockets;
using Ate.Visual;
using SimpleSharp.Gui.Controls;

internal static partial class VisualChecks
{
    private static void AcquisitionUi(PcsWorkspace app, string root, string[] args)
    {
        PcsCase sample = new("group1", 6, "遥测", 0, 0, 300, 100, []);
        string project = Path.Combine(root,"read.atevis");
        var plan = new PcsPlan { Cases = [sample, sample with { Id = "group2" }] };
        plan.Create("ReadTelemetryWithAnExtendedProjectName", [6]).Save(project);
        app.Open(project);
        var desk = app.Desk;
        PcsCase Row(int i = 0) => desk.Project.Pcs!.Cases[i];
        app.Page("检测方案");
        app.Section("点表映射");
        var protocol = app.Panel("Inspector").Children.OfType<ComboBox>().First();
        protocol.SelectedIndex = 2;
        app.Ui.WaitForIdle();
        app.Choose("Inspector","应用点表");
        Check(Row().Input == null, "no guessed register addresses");
        desk.Log.ClearLog();
        protocol.SelectedIndex = 0;
        app.Ui.WaitForIdle();
        var panel = (Panel)app.Panel("Board").Children.OfType<Border>().Single().Child!;
        var lines = panel.Children.OfType<Grid>().ToArray();
        ((ComboBox)lines[1].Children[1]).SelectedIndex = 1;
        ((ComboBox)lines[1].Children[3]).SelectedIndex = Array.IndexOf(PcsCapture.Channels.Keys.ToArray(),"Run");
        ((TextBox)lines[2].Children[1]).Text = "1";
        ((TextBox)lines[2].Children[3]).Text = "1";
        app.Choose("Inspector","应用点表");
        Check(Row().Input is { Trigger: PcsTrigger.Rising, Before: 1, Points.Length: 4 }, "apply points " + desk.Status);
        if (args.Contains("--capture")) app.Capture("pcs-points");
        string file = Path.Combine(root, "meter.json");
        desk.ChoosePointFile = _ => file;
        app.Choose("Inspector","导出已应用点表");
        app.Choose("Inspector","移除点表");
        Check(Row().Input == null, desk.Status);
        app.Choose("Inspector","导入点表");
        app.Choose("Inspector","复用到 1 个空白工况");
        Check(Row().Input != null && Row(1).Input?.Digest() == Row().Input!.Digest(), "reuse input");
        app.Button("Undo");
        Check(Row(1).Input == null, "undo reuse");
        app.Section("设备采集");
        var status = desk.Shell.Find<TextBlock>("Header");
        Check(status.Text.Contains("只读采集"), "read-only indicator " + status.Text);
        using var server = new TcpListener(IPAddress.Loopback,0);
        server.Start();
        var endpoint = (IPEndPoint)server.LocalEndpoint;
        var host = app.Panel("Inspector").Children.OfType<TextBox>().ToArray();
        host[0].Text = endpoint.Address.ToString();
        host[1].Text = endpoint.Port.ToString();
        app.Choose("Inspector","开始只读采集");
        Check(!desk.Busy && desk.Status.Contains("核对"), "no auto connect");
        desk.Log.ClearLog();
        if (args.Contains("--capture")) app.Capture("pcs-device");
        void Start()
        {
            app.Panel("Inspector").Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            app.Choose("Inspector","开始只读采集");
            Check(desk.Busy, "read pending " + desk.Status);
        }
        void Wait()
        {
            Check(desk.Pending.Wait(5000), "record timeout");
            app.Ui.WaitForIdle();
            Check(!desk.Busy, "read retired " + desk.Status);
        }
        Start();
        using (var peer = server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult())
        {
            app.Button("Stop");
            Wait();
            Check(Row().Capture == null && desk.Status.Contains("取消"), desk.Status);
        }
        Start();
        using (var peer = server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult())
        {
            peer.GetStream().Write("0,0,0,0,0\n100,0,2,0,0\n200,1,4,1,4\n300,1,6,1,6\n"u8);
            Wait();
        }
        Check(Row().Capture is { Source:"回环", StartMs:100, Timing.MaxErrorMs:0 } &&
            !System.Text.Encoding.UTF8.GetString(desk.Project.Bytes()).Contains("127.0.0.1"), "capture and endpoint " + desk.Status);
        app.Section("采集记录");
        string times = Path.Combine(root, "sample-times.csv");
        desk.ChooseRecording = _ => times;
        app.Choose("Inspector","导出原始时刻 CSV");
        Check(File.ReadAllLines(times).Last() == "2,300,200,0", "raw time export");
        app.Button("Undo");
        Check(Row().Capture == null && Row().Input != null, "undo device capture");
        app.Ui.Window.RequestResize(1024, 640);
        app.Ui.WaitForIdle();
        app.Section("点表映射");
        var title = desk.Shell.Find<TextBlock>("HeaderProject");
        Check(status.Text.Contains("记录复算") && status.Text.Contains("已修改") &&
            title.ToolTipText == title.Text && title.Text.Contains(desk.Project.Name) &&
            title.WindowBounds.Width > 80 && title.WindowBounds.Right < status.WindowBounds.X &&
            status.WindowBounds.Width >= 120 && status.WindowBounds.Right <= 1024,
            $"compact heading {title.WindowBounds} {status.WindowBounds} {status.Text}");
        if (args.Contains("--capture")) app.Capture("pcs-points-small");
        app.Ui.Window.RequestResize(1440, 900);
        app.Ui.WaitForIdle();
    }
}
