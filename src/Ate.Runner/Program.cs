using Ate;
using Ate.Controls;
using Ate.Runner;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Platform;
using SimpleSharp.TestEngine;

if (args is ["--script-worker"]) return ScriptWorker.Serve();
var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Ate.Net", "Runner", "Simulation");
if (args is ["--session", var destination])
{
    try { return OperatorSession.Run(Path.GetFullPath(destination)); }
    catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
}
if (args is ["--run", var package, var folder, ..] && args.Length is 4 or 7)
{
    try
    {
        var plan = RunPackage.Open(package);
        if (plan.Operation.Review || plan.Operation.Checks.Length != 0)
            throw new InvalidOperationException("需要逐项确认或结果签收，请使用窗口或 --session。");
        var inputs = args[3..].Select((serial,i) => new StationInput("ABCD"[i].ToString(), serial)).ToArray();
        var batch = await plan.RunAsync(Path.GetFullPath(folder), inputs, default);
        Console.WriteLine(batch.Directory);
        if (batch.Results.Any(r => r.State != TestRunState.Completed || !r.EvidenceComplete ||
            r.Verdict is not (TestVerdict.Pass or TestVerdict.Fail))) return 3;
        return batch.Results.Any(r => r.Verdict == TestVerdict.Fail) ? 1 : 0;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
}
if (args.Length >= 2 && args[0] == "--data-root" && !string.IsNullOrWhiteSpace(args[1]))
{
    storage = Path.GetFullPath(args[1]);
    args = args[2..];
}
if (args.Length > 1 || args.FirstOrDefault()?.StartsWith("--") == true) return 2;
return DesktopThread.Run(() =>
{
    using var app = new Application(BackendKind.Auto) { Theme = RunnerTheme.Value };
    using var platform = PlatformContext.Attach(app, new() { Identity = new("net.ate.runner") });
    var size = DesktopLayout.LaunchSize(app);
    using var window = platform.CreateWindow("ATE.NET Runner   |   测试操作台",
        Math.Min(size.Width, 1080), Math.Min(size.Height, 680), new() { Style = WindowStyle.Resizable });
    var logo = DesktopIcons.Bitmap("runner");
    var desktop = platform.ForWindow(window);
    desktop.SetIcons(new(new PlatformImage(logo.Width, logo.Height, logo.Pixels.Span)));
    desktop.SetSizeConstraints(new(DesktopLayout.MinimumSize));
    var model = new RunnerModel(app.Dispatcher, storage);
    var view = new RunnerWindow(model);
    window.Mount(view);
    using var bindings = new RunnerBindings(window, view);
    model.SelectPackage = () =>
    {
        var result = platform.Files.OpenFile(window, new()
        {
            Title = "打开可信的本地运行包", Filters = [new("ATE.NET 运行包", "*.atepkg")]
        });
        if (result.Outcome == FileDialogOutcome.Cancelled) return null;
        if (!result.Succeeded) throw new IOException("文件选择失败，" + result.Outcome);
        return result.Paths.Single();
    };
    if (args.Length == 1) model.Load(args[0]);
    try { app.Run(window); }
    finally { model.Stop(); model.Pending.GetAwaiter().GetResult(); }
    return 0;
});
