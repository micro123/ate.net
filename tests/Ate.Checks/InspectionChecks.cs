using Ate;
using Ate.Components;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void SignedInspections(string root,ComponentLibrary library)
    {
        var lab = Laboratory().SimulateMissing(34);
        var plan = lab with
        {
            Cases=lab.Cases.Reverse().Select(c => c with { Capture=c.Capture! with { Source="文件回放" } }).ToArray()
        };
        PcsEvidence[] Review(int n) => PcsCheck.For(n).Select(check => new PcsEvidence(check.Id,PcsDecision.Pass,
            "仿真检查记录","SIM","示例","复核",plan.Session.Date!.Value,plan.ReviewScope(n))).ToArray();
        string proof = Path.Combine(root,"evidence.txt");
        File.WriteAllText(proof,"test observation");
        var evidence = Review(1);
        evidence[0] = evidence[0] with { Attachment=PcsAttachment.Read(proof) };
        File.Delete(proof);
        plan = plan with { Evidence=[..evidence,..Review(34)] };
        var project = plan.Create("Signed",[1,34]).Upgrade(library).Project;
        var file = RunPackage.Publish(root,project);
        var package = RunPackage.Open(file);
        try { package.ValidateInputs([new("A","OTHER")]); throw new Exception("serial accepted"); }
        catch (ArgumentException) {}
        var batch = package.RunAsync(root,[new("A",lab.Session.Serial)],default).GetAwaiter().GetResult();
        var run = batch.Results.Single();
        Check(run.State == TestRunState.Completed && run.Verdict == TestVerdict.Pass &&
            ClauseSummary.Read(run).Length == 2,"signed inspection run " + string.Join(" ",run.Errors) +
            string.Join(" ",run.Steps.SelectMany(s => s.Diagnostics)));
        var key = new RunKey(batch.Id,run.StationRunId);
        var history = new RunArchive(root).ReadAsync(key).Result;
        var recovered = history.Snapshot!.InspectionPlan()!;
        Check(history.IntegrityVerified && plan.ReviewScope(34) == recovered.ReviewScope(34) &&
            recovered.Cases.Select(c => c.Id).SequenceEqual(plan.Cases.Select(c => c.Id)) &&
            recovered.Cases[0].Fingerprint(plan) == recovered.Cases[0].Capture!.ConditionHash,"original basis and order");
        recovered.Evidence[0].Attachment!.Export(proof);
        Check(File.ReadAllText(proof) == "test observation" &&
            HistoryReport.Build(PcsPlan.StandardReport,key,history).Html().Contains("SIM"),"archive proof and report");
        var changed = (project with { Pcs=plan with { Session=plan.Session with { Site="已变更" } } }).Sync();
        var rerun = VisualRun.Execute(root,changed,[new("A",lab.Session.Serial)],default).Result.Results.Single();
        Check(rerun.Verdict == TestVerdict.Indeterminate &&
            rerun.Steps.SelectMany(s => ComponentLine.Read(s.Outputs)).Any(l => l.Text.Contains("依据已变更")),
            "different evidence scope cannot satisfy clauses");
        var data = project.Inspections!;
        var first = data.Evidence[0];
        Reject(() => (project with { Inspections=data with
            { Evidence=[first with { File=first.File! with { Content=[1,2] } },..data.Evidence.Skip(1)] } }).Validate());
        Console.WriteLine("Report, attachment, serial lock, source order, repeated clause and invalidated approval passed");
    }

    private static void InspectionComparison(string root,ComponentLibrary library)
    {
        var plan = new PcsPlan().SimulateMissing(34);
        var legacy = plan.Create("Recheck",[34]);
        var subject = legacy.Upgrade(library).Project;
        var archive = new RunArchive(root);
        ArchivedRun Run(VisualProject source)
        {
            string serial = source.RequiredSerial == "" ? "RECHECK" : source.RequiredSerial;
            var batch = VisualRun.Execute(root,source,[new("A",serial)],default).GetAwaiter().GetResult();
            return archive.ReadAsync(new(batch.Id,batch.Results.Single().StationRunId)).GetAwaiter().GetResult();
        }
        var original = Run(subject);
        var first = plan.Cases[0];
        var cap = first.Capture!;
        var columns = cap.Unpack(first).Columns.Values.ToArray();
        columns[0][0] += 1;
        var another = PcsCapture.Pack(plan,first,cap.Source,cap.Clock,cap.StartMs,cap.Mapping,columns);
        var changed = plan with
        {
            Cases=[first with { Capture=another },..plan.Cases[1..]],
            Session=plan.Session with { Serial="RECHECK-2" }
        };
        var next = (subject with { Pcs=changed }).Sync();
        var page = next.InsertView(next.Blocks[0],new("compare","比较",[]),"group",0,0);
        var record = Run(next.WithDisplay(new([page],[])));
        var a = PcsComparison.Readings(original.Run);
        var b = PcsComparison.Readings(record.Run);
        Check(PcsComparison.Compatible(original,record) && a.Count == 26 && b.Count == 26 &&
            a.Keys.Any(k => b.TryGetValue(k,out double v) && v != a[k]),"changed samples, same inputs and independent layout");
        Check(!PcsComparison.Compatible(original,Run(legacy)),"calculation versions must not mix");
        var firstFile = first with { Capture=cap with { Source="文件回放" } };
        Check(!PcsComparison.Compatible(original,Run((subject with
        {
            Pcs=plan with { Cases=[firstFile,..plan.Cases[1..]] }
        }).Sync())),"different source must not mix");
        var alternate = library with
        {
            Version=library.Version+1,
            Nodes=library.Nodes.Select(n => n.Managed is { } call ? n with
            {
                Managed=call with { Module=call.Module with { Digest=new string('B',64) } }
            } : n).ToArray()
        };
        Reject(() => subject.ReplaceLibraries(alternate));
        Check(subject.Libraries!.Single().Pin == library.Pin(),"algorithm change cannot silently inherit approval");
        var chosen = library.Nodes.Single(n => n.Clause == "34");
        var program = chosen.Conditions!;
        var updated = chosen with { Conditions=program with { Limits=program.Limits.Select(l => l with { Limit=99 }).ToArray() } };
        var section = library.Catalog!.Sections.Single(s => s.Node == chosen.Key);
        var stamp = InspectionSet.Rules(chosen,section);
        Check(InspectionSet.Rules(updated,section) != stamp &&
            InspectionSet.Rules(chosen with { Title="外观调整",View=null },section) == stamp,
            "rule changes invalidate the stamp, titles and view changes do not");
        var author = Laboratory().SimulateMissing(11).SimulateMissing(34);
        PcsEvidence Entry(int n) => new(PcsCheck.For(n)[0].Id,PcsDecision.Pass,"test","SIM-LOG","甲","乙",
            author.Session.Date!.Value,author.ReviewScope(n));
        var signed = (author with { Evidence=[Entry(11),Entry(34)] }).Create("Reviewed",[11,34]).Upgrade(library).Project;
        var upgrade = signed.RebindInspections(alternate);
        var restored = upgrade.Project.InspectionPlan()!;
        Check(upgrade.Evidence.SequenceEqual(["C11-01"]) && upgrade.Clauses.Length == 54 &&
            signed.InspectionPlan()!.Prepare(11).Verified == 1 && restored.Prepare(11).Verified == 0 &&
            restored.Prepare(34).Verified == 1 && restored.Evidence[0].Reference == "SIM-LOG" &&
            restored.Evidence[0].Scope == author.ReviewScope(11),"preserve evidence, invalidate only changed algorithm");
        var persisted = Path.Combine(root,"rebound.atevis");
        upgrade.Project.Save(persisted);
        var reopen = VisualProject.Read(persisted);
        var after = reopen.InspectionPlan()!;
        Check(after.Prepare(11).Verified == 0 && after.Evidence[0].ApprovedRules != after.Evidence[0].CurrentRules,
            "stale after reopening");
        var unrelated = (reopen with { Pcs=after with { Evidence=[after.Evidence[0]] } }).Sync();
        Check(unrelated.InspectionPlan()!.Prepare(11).Verified == 0,"editing another item cannot reactivate old evidence");
        var checkedAgain = (reopen with { Pcs=after with { Evidence=[Entry(11),after.Evidence[1]] } }).Sync();
        Check(checkedAgain.InspectionPlan()!.Prepare(11).Verified == 1,"explicit new review");
        var rollback = upgrade.Project.RebindInspections(library);
        Check(rollback.Project.Digest() == signed.Digest(),"explicit rollback restores original stamp and data");
        Console.WriteLine("Cross-batch deltas, calculation and source isolation, review invalidation and rollback passed");
    }

    internal static void Inspections(string root,string[] args)
    {
        Check(typeof(PcsRecorder).Assembly == typeof(VisualDesk).Assembly &&
            typeof(PcsDevice).Assembly == typeof(VisualDesk).Assembly && typeof(PcsCan).Assembly == typeof(VisualDesk).Assembly &&
            typeof(PcsTimingLog).Assembly == typeof(VisualRun).Assembly &&
            typeof(VisualRun).Assembly.GetReferencedAssemblies().All(r =>
                !r.Name!.StartsWith("SimpleSharp.Communication") && r.Name != "System.IO.Ports"),"offline engine boundary");
        // A missing optional module is intentional. Reading and pure clauses must remain available.
        var pin = new LibraryPin("pcs.analysis",1,new string('A',64));
        var library = PcsLibrary.Create(pin);
        string path = Path.Combine(root,"inspections.atelib");
        library.Save(path);
        library = ComponentLibrary.Read(path);
        string raw = File.ReadAllText(path);
        Check(!raw.Contains("T34-") && !raw.Contains("Inspector") && !raw.Contains("Serial") && !raw.Contains("SourceHash"),
            "no site configuration or evidence in a library");
        var catalog = library.Catalog!;
        var forms = catalog.Sections.SelectMany(s => s.Forms).ToArray();
        Check(catalog.Panels.Length == 12 && catalog.Sections.Length == 60 && forms.Length == 41 &&
            forms.Sum(f => f.Fields.Length) == 201 && library.Nodes.Count(n => n.Managed != null) == 54 &&
            library.Nodes.Count(n => n.Checklist) == 5 && library.Nodes.Single(n => n.Clause == "34").Conditions != null,
            "complete catalog and resource count");
        Console.WriteLine($"Catalog {new FileInfo(path).Length} bytes: 60 sections, 41 forms, 201 fields");
        var complete = PcsExamples.Complete();
        var upgraded = complete.Upgrade(library);
        var project = upgraded.Project;
        string dest = Path.Combine(root,"upgraded.atevis");
        project.Save(dest);
        project = VisualProject.Read(dest);
        Check(upgraded.Before == complete.Digest() && project.Digest() == upgraded.Project.Digest() && project.Pcs == null &&
            project.Blocks.All(b => b.Component != null && b.Kind == BlockKind.Component) && project.Tables?.Length == 60 &&
            project.InspectionPlan()!.Cases.Length == complete.Pcs!.Cases.Length && project.Operation.Order == "A" &&
            complete.Blocks.All(b => b.Kind == BlockKind.Inspection),"migration and preservation");
        Reject(() => VisualRun.Check(project));
        var first = project.Inspections!.Conditions[0];
        var corrupted = project.Inspections with { Conditions=[first with { Row="orphan" },..project.Inspections.Conditions.Skip(1)] };
        Reject(() => (project with { Inspections=corrupted }).Validate());
        Reject(() => (project with { Inspections=project.Inspections with { Serial="changed" } }).Validate());
        Reject(() => project.RemoveLibrary(PcsLibrary.Id));

        var source = PcsExamples.Power().Pcs!;
        var single = source.Create("NoExtensions",[34,34]) with
        {
            Blocks=[PcsPlan.Inspection(34,"original"),PcsPlan.Inspection(34,"repeat")]
        };
        var demo = single.Upgrade(library).Project;
        var page = demo.InsertView(demo.Blocks[0],new("page","效率",[]),"eff",0,0);
        demo = demo.WithDisplay(new([page],[]));
        var package = RunPackage.Open(RunPackage.Publish(root,demo));
        var run = package.RunAsync(root,[new("A","ONLY-34")],default).GetAwaiter().GetResult().Results.Single();
        Check(run.State == TestRunState.Completed && run.Verdict == TestVerdict.Pass &&
            ClauseSummary.Read(run) is [{ Executions:2,Verdict:TestVerdict.Pass }],"module-free efficiency in catalog " +
            string.Join(" ",run.Errors) + string.Join(" ",run.Steps.SelectMany(s => s.Diagnostics)));
        var archive = new RunArchive(root);
        var key = new RunKey(run.CampaignId!.Value,run.StationRunId);
        var stored = archive.ReadAsync(key).Result;
        var report = HistoryReport.Build(PcsPlan.StandardReport,key,stored);
        Check(report.Pcs is { Chapters:[{Executions:2,Rows.Length:52,Status:"合格"}],Version:PcsLibrary.Calculation } &&
            report.Html().Contains("最大充电效率") && VisualOutputs.History(stored).Snapshots.Count(s => s.Identity.Output == "result") == 2,
            "full report retains both invocations and one chapter");
        SignedInspections(root,library);
        InspectionComparison(root,library);
        Console.WriteLine($"Round-tripped {upgraded.Cases} configured cases. Two offline declarative calls passed.");
    }
}
