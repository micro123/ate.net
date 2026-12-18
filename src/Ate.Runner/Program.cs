using Ate;
using Ate.Controls;
using Ate.Runner;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Platform;
using SimpleSharp.TestEngine;

if (args is ["--script-worker"]) return ScriptWorker.Serve();
StationProfile? profile = null;
if (args is ["--stations", var path, ..])
{
    try { profile = StationProfile.Read(path); }
    catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
    args = args[2..];
}
var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Ate.Net", "Runner", "Simulation");
if (args is ["--session", var destination])
{
    try { return OperatorSession.Run(Path.GetFullPath(destination), profile); }
    catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
}
if (args is ["--run", var package, var folder, ..] && args.Length >= 4)
{
    try
    {
        var plan = RunPackage.Open(package);
        if (profile != null) plan = plan.WithStations(profile);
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
    if (profile != null) model.Configure(profile);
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
    model.ChooseStations = save =>
    {
        var result = save
            ? platform.Files.SaveFile(window, new()
            {
                Title = "导出工位配置", DefaultName = "bench", DefaultExtension = "atestations",
                Filters = [new("工位配置", "*.atestations")]
            })
            : platform.Files.OpenFile(window, new()
            {
                Title = "打开工位配置", Filters = [new("工位配置", "*.atestations")]
            });
        if (result.Outcome == FileDialogOutcome.Cancelled) return null;
        if (!result.Succeeded) throw new IOException("文件选择失败，" + result.Outcome);
        return result.Paths.Single();
    };
    if (args.Length == 1) model.Load(args[0]);
    try { app.Run(window); }
    finally { model.StopAll(); model.Pending.GetAwaiter().GetResult(); }
    return 0;
});
