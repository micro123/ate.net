using Ate;
using Ate.Components;
using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    internal static void ViewUpgrade(string root,string[] args)
    {
        var plan=new PcsPlan().SimulateMissing(34);
        var extra=plan.Cases[1] with { Id="extra",Capture=null };
        var original=EfficiencyLibrary.Example(plan);
        var both=EfficiencyLibrary.Add(original,plan with { Cases=[..plan.Cases,extra] },"retest","效率复测");
        var before=both.Digest();
        var library=both.Libraries!.Single().Content;
        var node=library.Nodes.Single();
        var template=node.View!;
        var page=both.Display!.Pages.Single();
        var revised=template with { Version=2,Views=template.Views.Select(v => v.Id switch
        {
            "charge" => v with { Title="充电峰值",Precision=3 },
            "dcTrend" => v with { Binding=v.Binding with { Window=new(200,220,"s") } },
            _ => v
        }).ToArray() };
        var preferred=node with { UseViewByDefault=true };
        var preferenceOnly=library with { Version=2,Nodes=[preferred] };
        Check(both.Review(preferenceOnly).Changes is [var detail] && detail.Contains("默认视图") &&
            both.ReplaceLibraries(preferenceOnly).Display!.Pages.Single().Views.SequenceEqual(page.Views),
            "preference is a layout choice, not a changed calculation or a rewrite of bound views");
        Reject(() => (preferenceOnly with { Nodes=[preferred with { View=null }] }).Validate());
        Reject(() => (preferenceOnly with { Nodes=[preferred,preferred with
            { Key="other",View=template with { Key="duplicate" } }] }).Validate());
        var conflict=preferenceOnly with { Id="other" };
        Reject(() => both.ReplaceLibraries(preferenceOnly,conflict));
        Check(both.Digest()==before,"ambiguous defaults cannot alter locked project");
        var v2=library with { Version=2,Nodes=[preferred with { View=revised }] };
        var first=RunPackage.Publish(root,both);
        var moved=both.RebindGroup(page,"power","retest","D");
        Check(moved.Views.All(v => v.Binding.Source is { Instance:"retest",Station:"D" }) &&
            moved.Views.Last().Binding.Rows!.Single().SelectedBy=="power_conditions" &&
            moved.Views.Select(v => v.Bounds).SequenceEqual(page.Views.Select(v => v.Bounds)),
            "whole group changes instance and station only");
        Check(moved.Name=="效率复测" && both.RebindGroup(page with { Name="自定义" },"power","retest").Name=="自定义",
            "follow generated page name and preserve custom names");
        var unbound=both.RebindGroup(moved,"power","initial");
        Check(unbound.Views.All(v => v.Binding.Source is { Instance:"initial",Station:"D" }),"preserve station");
        Reject(() => both.RebindGroup(page,"power","initial","Z"));
        Reject(() => both.RebindGroup(page,"power","absent"));
        Reject(() => both.RebindGroup(page,"absent","initial"));
        VisualProject Display(ViewPage updated) => both.WithDisplay(both.Display! with { Pages=[updated] });
        var split=Display(page with { Views=[moved.Views[0],..page.Views[1..]] });
        Reject(() => RunPackage.Publish(root,split));
        var customized=Display(moved with { Views=[moved.Views[0] with { Precision=5 },..moved.Views[1..]] });
        Reject(() => customized.ReplaceLibraries(v2));
        var local=Display(moved with { Views=customized.Display!.Pages[0].Views.Select(v => v with { Origin=null }).ToArray() });
        Check(local.ReplaceLibraries(v2).Display!.Pages[0].Views[0].Precision==5,"detached views stay local");
        Check(both.Digest()==before && both.Review(v2).Changes.Any(s => s.Contains("v2")),"non-mutating review");
        var locked=Display(moved);
        var updated=locked.ReplaceLibraries(v2);
        var v=updated.Display!.Pages.Single().Views;
        Check(updated.Libraries!.Single().Content.Nodes.Single().UseViewByDefault &&
            v[0] is { Title:"充电峰值",Precision:3 } &&
            v.All(widget => widget.Origin!.Version==2 && widget.Binding.Source is { Instance:"retest",Station:"D" }) &&
            v[^1].Binding.Window==new ViewWindow(200,220,"s") &&
            updated.ReplaceLibraries(library).Digest()==locked.Digest(),"atomic version upgrade and rollback");
        var path=RunPackage.Publish(root,updated);
        var image=RunPackage.Open(path);
        Check(RunPackage.Open(first).Visual!.Digest()==before && image.Visual!.Digest()==updated.Digest(),
            "existing published version stays frozen");
        var batch=image.RunAsync(root,"ABCD".Select(c => new StationInput(c.ToString(),"LINK-"+c)).ToArray(),default).Result;
        var run=batch.Results.Single(r => r.StationId=="D");
        var archive=new RunArchive(root).ReadAsync(new(batch.Id,run.StationRunId)).Result;
        var frame=VisualOutputs.History(archive);
        var source=v[0].Binding.Source;
        Check(archive.IntegrityVerified && archive.ReportVerified &&
            frame.Calls(source,"D").Single().Notices.Single().Rows.SequenceEqual(["T34-02","extra"]) &&
            frame.Calls(source with { Instance="initial" },"D").Single().Verdict==TestVerdict.Pass,
            "independent archived calls from rebound instance");
        MeterUpgradeConflict();
        string sourcePath=Path.Combine(root,"upgrade.atevis");
        both.Save(sourcePath);
        var file=Path.Combine(root,"v2.atelib");
        v2.Save(file);
        using var app=new PcsWorkspace(root);
        var desk=app.Desk;
        app.Open(sourcePath);
        app.Page("视图设计");
        ComboBox Choice(string key) => app.Panel("Inspector").Children.OfType<ComboBox>().Single(c => c.AccessibleName==key);
        Choice("组合实例").SelectedIndex=1;
        Choice("组合工位").SelectedIndex=5;
        app.Ui.WaitForIdle();
        if (args.Contains("--capture")) OutputPicture(app.Ui,"group-change");
        app.Choose("Inspector","整组重新绑定");
        Check(desk.Project.Digest()==locked.Digest(),"Studio instance and slot "+desk.Status);
        app.Button("Undo");
        Check(desk.Project.Digest()==before,"undo rebind");
        app.Button("Redo");
        app.Page("工程引用");
        desk.ChooseLibraries=() => [file];
        app.Choose("Tools","添加引用");
        Check(desk.Project.Digest()==locked.Digest(),"review retains current group");
        app.Choose("Board","确认切换版本");
        Check(desk.Project.Digest()==updated.Digest(),"commit revised view snapshot "+desk.Status);
        app.Page("视图设计");
        Choice("组合工位").SelectedIndex=1;
        app.Choose("Inspector","整组重新绑定");
        app.Button("Run");
        Check(desk.Pending.Wait(20000),"versioned trial timeout");
        Loaded(app.Ui,() => !desk.Busy && desk.Designer?.Preview.SelectedIndex==3);
        var canvas=desk.DesignCanvas!;
        var table=canvas.View("power_conditions");
        Check(table.Keys.Count==7 && !canvas.View("power_charge").Text.Contains("97.00"),"retest duplicate is visible");
        table.SelectRow("T34-02");
        Loaded(app.Ui,() => !canvas.Loading);
        Check(canvas.View("power_dcTrend").Plot.First==1000 && canvas.View("power_dcTrend").Plot.Last==1100,
            "linked selection on revised time interval");
        if (args.Contains("--capture")) OutputPicture(app.Ui,"group-retest");
        Console.WriteLine("Component group retargeting, linked duplicate review, upgraded frozen template and conflict rollback passed");
    }

    private static void MeterUpgradeConflict()
    {
        var sweep=VisualExamples.LoadSweep();
        var extraction=ComponentAuthor.Extract(sweep,["test"],"meter",1,"voltage","电压");
        var project=extraction.Apply(sweep);
        var block=project.Blocks.Single(b => b.Id=="test");
        var page=project.InsertView(block,new("sheet","两个组件",[]),"first",0,1);
        page=project.InsertView(block,page,"second",0,3);
        project=project.WithDisplay(new([page],[]));
        var lib=extraction.Library;
        var node=lib.Nodes.Single();
        var template=node.View!;
        var expanded=template with { Version=2,Views=template.Views.Select(w =>
            w with { Bounds=w.Bounds with { Height=3 } }).ToArray() };
        var v2=lib with { Version=2,Nodes=[node with { View=expanded }] };
        var old=project.Digest();
        Reject(() => project.ReplaceLibraries(v2));
        Check(old==project.Digest(),"layout collision must not switch the package");
        var aligned=template with { Version=2,Views=template.Views.Select(w => w with { Precision=4 }).ToArray() };
        var next=project.ReplaceLibraries(v2 with { Nodes=[node with { View=aligned }] });
        Check(next.Display!.Pages[0].Views.Select(v => v.Bounds.Y).SequenceEqual([1,1,3,3]) &&
            next.ReplaceLibraries(lib).Digest()==old,"two independent group offsets");
    }
}
