using Ate.Visual;
using System.Globalization;

internal static partial class VisualChecks
{
    private static void PcsBulk(string root)
    {
        string path = Path.Combine(root,"complete.atevis");
        PcsExamples.Complete().Save(path);
        var initial = VisualProject.Read(path).Pcs!;
        Check(initial.Cases.Length == 398, "default B2 case count");
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var refreshed = initial.UpdatePresets(initial with { Category = "A1", RatedV = 400, MinDcV = 550 });
            refreshed.Validate();
            foreach (var group in refreshed.Cases.GroupBy(c => c.Item))
                Check(group.Select(c => c.Fingerprint(refreshed)).SequenceEqual(
                    refreshed.Preset(group.Key).Select(c => c.Fingerprint(refreshed))), "refresh after reopening " + group.Key);
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Check(refreshed.AddPreset(27).AddPreset(31).AddPreset(32).Cases.Length == refreshed.Cases.Length,
                "portable mode labels");
        }
        finally { CultureInfo.CurrentCulture = before; }
        var special = initial with { Cases = initial.Cases.Select(c => c.Id == "T34-01" ? c with { Mode = "自定义" } : c).ToArray() };
        var changed = special.UpdatePresets(special with { MinDcV = 550 });
        Check(changed.Cases.Where(c => c.Item == 34).SequenceEqual(special.Cases.Where(c => c.Item == 34)) &&
            changed.Cases.Any(c => c.Item == 35 && c.DcV == 550), "preserve edited group");
        using var cts = new CancellationTokenSource();
        try { initial.SimulateMissing(34,cts.Token,_ => cts.Cancel()); throw new Exception("cancellation expected"); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        var once = initial.SimulateMissing(34);
        var again = once.SimulateMissing(34,progress: _ => throw new Exception("filled twice"));
        Check(once.Cases.SequenceEqual(again.Cases) && initial.Cases.All(c => c.Capture == null), "non destructive fill");
    }

    private static void PcsBulkUi(PcsWorkspace app, string[] args)
    {
        var desk = app.Desk;
        app.Button("New");
        app.Page("检测方案");
        app.Choose("Board","PCS · 完整检测方案");
        var initial = desk.Project;
        Check(initial.Blocks.Length == 60 && initial.Pcs?.Cases.Length == 398, "select full project " + desk.Status);
        app.Choose("Tools","仿真所选缺失工况");
        app.Button("Stop");
        Check(desk.Pending.Wait(30000),"cancel simulation");
        app.Ui.WaitForIdle();
        Check(!desk.Busy && desk.Project == initial && desk.Status.Contains("取消"), "no partial results " + desk.Status);
        app.Choose("Tools","仿真所选缺失工况");
        Check(desk.Pending.Wait(60000),"full simulation");
        app.Ui.WaitForIdle();
        Check(!desk.Busy && desk.Project.Pcs!.Cases.Length == 418 && desk.Project.Pcs.Cases.All(c => c.Capture != null),
            "full simulation " + desk.Status);
        app.Button("Undo");
        Check(desk.Project == initial, "undo batch");
        app.Button("Redo");
        app.Button("Run");
        Check(desk.Pending.Wait(90000),"full recalc");
        app.Ui.WaitForIdle();
        Check(!desk.Busy && desk.Status.Contains("待复核"), "full recalc " + desk.Status);
        app.Page("报告");
        if (args.Contains("--capture")) app.Capture("pcs-full");
    }
}
