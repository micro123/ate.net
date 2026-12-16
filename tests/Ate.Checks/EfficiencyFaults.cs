using Ate;
using Ate.Components;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void EfficiencyFaults(string root)
    {
        var plan = new PcsPlan().SimulateMissing(34);
        int comparisons = 0;
        OutputSnapshot Compare(PcsPlan source,string name)
        {
            var reference = source.Evaluate(PcsCatalog.Item(34),default);
            var project = EfficiencyLibrary.Example(source);
            var image = RunPackage.Open(RunPackage.Publish(root,project));
            var batch = VisualRun.Execute(root,image.Visual!,[new("A","COMPARE")],default,image.Version).Result;
            var run = batch.Results.Single();
            var record = new RunArchive(root).ReadAsync(new(batch.Id,run.StationRunId)).Result;
            Check(run.State == TestRunState.Completed && run.Verdict == PcsFinding.Overall(reference) &&
                record.IntegrityVerified && record.ReportVerified,name+" old="+PcsFinding.Overall(reference)+
                " new="+run.Verdict+" "+string.Join(" ",run.Errors));
            var frame = VisualOutputs.History(record);
            var snapshot = frame.Snapshots.Single(s => s.Identity.Instance == "initial");
            Check(snapshot.Root.Field("verdict").Value!.Text == run.Verdict.ToString(),name+" verdict");
            var actual = ComponentLine.Read(run.Steps.Single(s => s.Outputs.ContainsKey("component")).Outputs).ToArray();
            Check(actual.Where(r => r.Number.HasValue).Select(r => r.Number).SequenceEqual(
                reference.Where(r => r.Value.HasValue).Select(r => r.Value)),name+" numeric detail");
            foreach (var (field,direction) in new[] { ("chargeMax","充电"),("dischargeMax","放电") })
            {
                var reading = snapshot.Root.Field(field);
                var old = reference.FirstOrDefault(f => f.Name.StartsWith("最大"+direction) && f.Value.HasValue);
                if (old != null) Check(reading.Field("value").Value!.Number == old.Value &&
                    old.Name.Contains("· "+reading.Field("source").Value!.Text+" ·") &&
                    reading.Field("verdict").Value!.Text == old.Verdict.ToString(),name+" source "+field);
                else Check(!reading.Field("value").HasValue && reading.Field("reason").Value?.Text is { Length:>0 } &&
                    reading.Field("verdict").Value!.Text == "Indeterminate",name+" missing "+field);
            }
            comparisons++;
            return snapshot;
        }
        var c = plan.Cases;
        var duplicate = plan with { Cases=[..c,c[1] with { Id="extra",Capture=null }] };
        var repeated = Compare(duplicate,"unrecorded duplicate");
        Check(repeated.Notices.Single().Rows.SequenceEqual(["T34-02","extra"]) &&
            repeated.Notices[0].Message.Contains("重复工况") && repeated.Root.Field("cases").Value!.Items.Count == 7 &&
            repeated.Root.Field("dischargeMax").Field("value").HasValue,"both conflicting rows retained");
        Compare(plan with { Cases=[] },"empty");
        Compare(plan with { Cases=c[1..] },"missing");
        Compare(plan with { Cases=c.Reverse().ToArray() },"permuted");
        foreach (var row in new[]
        {
            c[0] with { Capture=null },c[0] with { Capture=null,PeriodMs=100 }, c[0] with { Capture=null,Level=50 },
            c[0] with { Capture=null,DurationMs=400000 }, c[0] with { Capture=null,Mode="反向" },
            c[0] with { Capture=null,TargetChannel="Pdc" }, c[0] with { Capture=null,Events=[new(1000,100)] },
            c[0] with { Capture=c[0].Capture! with { Source="文件回放" } }
        }) Compare(plan with { Cases=[row,..c[1..]] },"match "+row.Description);
        Compare(plan with { Cases=c.Select(r => r.Mode=="充电" ? r with { Capture=r.Capture! with { Source="文件回放" } } : r).ToArray() },
            "mixed across directions");
        PcsCase Levels(PcsPlan source,PcsCase row,double ac,double dc,double aux)
        {
            var measured = Measured(source,row,("Pac",_ => ac),("Pdc",_ => dc),("Paux",_ => aux));
            return measured with { Capture=measured.Capture! with { Source="仿真" } };
        }
        foreach (var (ac,dc,aux) in new[] { (-1d,99d,0d),(0,95,0),(100,-1,0),(100,95,-1),(100,102,1) })
            Compare(plan with { Cases=[Levels(plan,c[0],ac,dc,aux),..c[1..]] },"invalid "+ac+"/"+dc+"/"+aux);
        Compare(plan with { Cases=[Measured(plan,c[0],("Pac",_ => 99),("Pdc",_ => 96)),..c[1..]] },"missing channel");
        var incomplete = Compare(plan with
        {
            Cases=[..c[..3].Select(row => Levels(plan,row,100,89,0)),..c[4..]]
        },"failure and review");
        Check(incomplete.Verdict == TestVerdict.Fail && incomplete.Root.Field("dischargeMax").Field("verdict").Value!.Text ==
            "Indeterminate","independent review");
        foreach (var category in PcsCatalog.Categories)
        {
            var basis = new PcsPlan { Category=category }.AddPreset(34);
            double limit = category switch { "B2"=>95,"B3"=>94,_=>96 };
            var rows = basis.Cases.Reverse().Select(row => row.Mode == "充电"
                ? Measured(basis,row,("Pac",i => i%2==0 ? 89 : 109),("Pdc",_ => limit),("Paux",_ => 1))
                : Levels(basis,row,limit,99,1)).Select(r => r with { Capture=r.Capture! with { Source="仿真" } }).ToArray();
            var result = Compare(basis with { Cases=rows },"tie at limit "+category);
            Check(result.Verdict == TestVerdict.Pass && result.Root.Field("chargeMax").Field("source").Value!.Text == "T34-01" &&
                result.Root.Field("chargeMax").Type.Limits == new OutputLimits(limit) &&
                result.Root.Field("dischargeMax").Field("source").Value!.Text == "T34-04","stable extremum and single limit");
            var below = basis.Cases.Select(r => r.Mode == "充电" ? Levels(basis,r,100,limit-.0001,0) :
                Levels(basis,r,limit,100,0)).ToArray();
            Check(Compare(basis with { Cases=below },"below limit "+category).Verdict == TestVerdict.Fail,"no display rounding");
        }
        var standard = EfficiencyLibrary.Example();
        var table = standard.Tables![0];
        var record0 = table.Records[0];
        Reject(() => RunPackage.Publish(root,standard with { Tables=[table with { Records=[record0 with
            { ConditionHash=new string('A',64) },..table.Records[1..]] }] }));
        Reject(() => RunPackage.Publish(root,standard with { Tables=[table with { Records=[record0 with
            { Data=record0.Data[1..] },..table.Records[1..]] }] }));
        var block = standard.Blocks[0];
        Reject(() => RunPackage.Publish(root,standard with { Blocks=[block with { Component=block.Component! with
            { Inputs=block.Component.Inputs.Select(i => i.Key == "category" ? i with { Value=TestValue.String("A1") } : i).ToArray() } }] }));
        Console.WriteLine($"{comparisons} archive comparisons against the original efficiency calculation, including all categories and invalid data passed");
    }
}
