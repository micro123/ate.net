using Ate.Controls;
using Ate.Runner;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Platform;

return await RunnerCommand.Run(args, (instance, profile, package) => DesktopThread.Run(() =>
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
    using var host = new RunnerHost(instance, action => app.Dispatcher.TryPost(action), profile, "desktop");
    var model = new RunnerModel(host.Bench);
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
    if (package != null) model.Load(package);
    try { app.Run(window); }
    finally { model.StopAll(); model.Pending.GetAwaiter().GetResult(); }
    return 0;
}));
