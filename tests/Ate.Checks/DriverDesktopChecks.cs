using Ate.Extensions;
using Ate.Simulation;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;

internal static partial class StationChecks
{
    internal static void DriverDesktop(string root, string[] args)
    {
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "draft.atebench");
        string extension = Path.Combine(root, "module.ateext");
        DriverWorkspace view = null!;
        bool compact = args.Contains("--compact");
        using var ui = TestSession.Start("Studio · 驱动开发", () =>
        {
            view = new(Path.Combine(root, "data"), Application.Current!.Dispatcher,
                (kind, _) => kind == DriverFile.Pack ? extension : file);
            return view.Content;
        }, compact ? 800 : 1160, compact ? 480 : 800, args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen,
            initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        string Status() => ui.State(Locator.ByName("MethodStatus")).Text;
        string Log() => ui.State(Locator.ByName("MethodTrace")).Text;
        void Select(string field, int count)
        {
            ui.Focus(Locator.ByName(field));
            for (int i = 0; i < Math.Abs(count); i++) ui.PressKey(count > 0 ? Key.Down : Key.Up);
            ui.WaitForIdle();
        }
        void Type(string field, string value)
        {
            ui.Focus(Locator.ByName(field));
            ui.PressKey(Key.A, KeyModifiers.Ctrl);
            ui.CommitText(value);
            ui.WaitForIdle();
        }
        void Use(string name)
        {
            ui.WaitForIdle();
            ui.Click(Locator.ByName(name));
            ui.WaitForIdle();
        }
        void Finish() => Until(ui, () => !view.Busy, () => Status() + Log());
        Select("设备接口", 1);
        Check(view.Snapshot().Domain == SimulationRuntime.Load, "interface selection");
        Type("驱动标识", "workshop-load");
        Type("驱动版本", "1.2.0");
        Type("DeviceScript", "module.exports = {};");
        Use("CheckDriver");
        Check(Status().Contains("setCurrent"), "missing methods " + Status());
        Use("DriverTemplate");
        Use("DriverTemplate");
        Check(view.Snapshot().Source == "module.exports = {};", "template undo");
        Use("DriverTemplate");
        var script = view.Snapshot().Source + "\n// fixture for visual project";
        Type("DeviceScript", script);
        Type("方法参数", "0.75");
        Select("通信方式", 1);
        Type("监视表达式", "current");
        var draft = view.Snapshot();
        Check(draft is { Id:"workshop-load", Release:"1.2.0", Link.Transport:"uart", Input:0.75 }
            && draft.Source.ReplaceLineEndings("\n") == script.ReplaceLineEndings("\n"), draft.ToString());
        Use("CheckDriver");
        Check(Status().Contains("4 个方法"), Status());
        Use("SaveDriver");
        Select("设备接口", 1);
        Check(view.Snapshot().Domain == SimulationRuntime.Meter, "meter template");
        Select("设备接口", -1);
        Check(view.Snapshot() == draft, "switching interfaces loses work");
        Use("OpenDriver");
        Check(view.Snapshot() == draft, "reopen");
        Use("PackDriver");
        Check(DriverPackage.Read(extension).Driver == draft.Check() && DeviceExtensionStore.Local.Read().Installed.Length == 0,
            "standalone extension with separate install");
        Use("ConnectDriver");
        Finish();
        Check(Status().Contains("已核验"), Status() + Log());
        Type("监视表达式", "current");
        ui.Focus(Locator.ByName("DeviceScript"));
        ui.PressKey(Key.Home, KeyModifiers.Ctrl);
        ui.PressKey(Key.Down);
        ui.PressKey(Key.Down);
        ui.PressKey(Key.F9);
        Check(Status().Contains('3'), Status());
        Use("RunMethod");
        Until(ui, () => view.Paused || !view.Busy, Status);
        Check(view.Paused && Log().Contains("current"), Status() + Log());
        Preview(ui, args, "driver");
        Use("StepMethod");
        Until(ui, () => view.Paused || !view.Busy, Status);
        Check(view.Paused && Status().Contains('4'), Status());
        Use("ResumeMethod");
        Finish();
        Check(Status().Contains("已完成") && !Log().Contains("CURR "), Status() + Log());
        Use("RunMethod");
        Until(ui, () => view.Paused || !view.Busy, Status);
        Use("StopMethod");
        Finish();
        Check(!Status().Contains("已完成"), Status());
        Select("设备接口", 2);
        Select("显示方式", 2);
        Use("RunMethod");
        Finish();
        Check(Log().Contains("010300000001840A") && Status().Contains("23.5"), Status() + Log());
        Preview(ui, args, "wire");
        Use("RunMethod");
        Finish();
        Check(!Log().Contains("010300000001840A") && Status().Contains("23.5"), "raw consent must expire");
        Select("模拟故障", 1);
        Use("RunMethod");
        Finish();
        Check(Status().Contains("隔离"), Status() + Log());
        Select("设备接口", Array.IndexOf(SimulationRuntime.Domains, StandardDomains.Scope) - 3);
        Check(view.Snapshot().Domain == StandardDomains.Scope, "select oscilloscope");
        Select("DeviceField_channel", 1);
        Select("DeviceField_coupling", 1);
        Type("DeviceField_timebase_count", "257");
        Use("CheckDriver");
        Check(Status().Contains("256"), "sample budget " + Status());
        Type("DeviceField_timebase_count", "128");
        Type("DeviceField_timebase_interval", "500");
        var scoped = view.Snapshot();
        Check(StandardDomains.Sampling(scoped.Settings!.Fields) is { Channel:"CH2", Coupling:"AC", Count:128, PeriodSeconds:.0005 },
            "scope parameters");
        Use("RunMethod");
        Finish();
        Check(Status().Contains("128 点") && Status().Contains("已完成"), Status() + Log());
        Preview(ui, args, "scope-driver");
        file = Path.Combine(root, "scope.atebench");
        Use("SaveDriver");
        Check(DriverDraft.Open(File.ReadAllBytes(file)) == scoped, "scope round trip");
        Select("设备接口", Array.IndexOf(SimulationRuntime.Domains, FrameDomains.Tcp) -
            Array.IndexOf(SimulationRuntime.Domains, StandardDomains.Scope));
        Type("DeviceField_address", "15");
        Use("CheckDriver");
        Check(Status().Contains("15"), "register range " + Status());
        Use("OpenDriver");
        Check(view.Snapshot() == scoped, "reopen complex settings");
        Console.WriteLine("Studio driver workspace · draft, template undo, breakpoints, variables, cancel, package, frames and CRC isolation passed");
    }
}
