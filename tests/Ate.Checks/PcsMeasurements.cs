using Ate;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static PcsMeasurement Measured(string code, params double[] values) => new(code,"测点1","EXT-01",values);

    private static PcsPlan Confirmed(PcsPlan plan, int n) => plan with
    {
        Evidence = PcsCheck.For(n).Select(c => new PcsEvidence(c.Id,PcsDecision.Pass,"核对记录","EXT-01",
            "示例","复核",plan.Session.Date!.Value,plan.ReviewScope(n))).ToArray()
    };

    private static void MeasurementChecks(string root)
    {
        var p = Laboratory();
        TestVerdict Result(PcsMeasurement row, PcsPlan? basis = null) => PcsFinding.Overall(row.Read(basis ?? p));
        TestVerdict Evaluated(PcsPlan plan) => PcsFinding.Overall(plan.Evaluate(PcsCatalog.Item(41),default));
        foreach (var spec in PcsPlan.Measures.Values)
            Check(spec.Fields.All(f => f.Choices == null || f.Integer && f.Min == 0 && f.Max == f.Choices.Length-1),
                "choice range " + spec.Code);
        var bond = Measured("bond",.1);
        var first = p with { Measurements = [bond] };
        var valid = Confirmed(first,41);
        Check(Evaluated(first) == TestVerdict.Indeterminate && Evaluated(valid) == TestVerdict.Pass,"measurement needs review");
        var changed = valid with { Measurements = [Measured("bond",.09)] };
        Check(Evaluated(changed) == TestVerdict.Indeterminate && changed.ReviewScope(42) == p.ReviewScope(42),"scoped changes");
        var second = Measured("bond",.10001) with { Location = "<输出>",Reference = "ABC&DEF" };
        var failure = Confirmed(p with { Measurements = [bond,second] },41);
        Check(Evaluated(failure) == TestVerdict.Fail,"cannot confirm over a hard limit");
        Reject(() => (p with { Measurements = [bond,bond] }).Validate());
        Reject(() => (p with { Measurements = [Measured("other",0)] }).Validate());
        Reject(() => (p with { Measurements = [Measured("ip",2.1,0)] }).Validate());
        Reject(() => (p with { Measurements = [Measured("bond",-1)] }).Validate());
        Reject(() => (p with { Measurements = [Measured("bond",double.NaN)] }).Validate());
        Check(Result(Measured("ip",2,0)) == TestVerdict.Pass && Result(Measured("ip",6,3),p with {Outdoor=true}) == TestVerdict.Fail,
            "individual IP digits");
        Check(Result(Measured("insulation",60,250,60,1)) == TestVerdict.Pass &&
              Result(Measured("insulation",250,250,60,1)) == TestVerdict.Indeterminate &&
              Result(Measured("insulation",1000,1000,60,.99)) == TestVerdict.Fail &&
              Result(Measured("insulationA2",1001,2500,60,1000),p with { Category="A2" }) == TestVerdict.Pass &&
              Result(Measured("insulationA2",1001,2500,60,1000)) == TestVerdict.Indeterminate,"A2 unit and insulation tiers");
        Check(Result(Measured("touchAc",3.5,2)) == TestVerdict.Pass &&
            Result(Measured("touchDc",1,10.01)) == TestVerdict.Indeterminate &&
            Result(Measured("residual",6,5)) == TestVerdict.Pass &&
            Result(Measured("residual",5.1,6)) == TestVerdict.Indeterminate,"alternative provisions");
        var project = failure.Create("InspectionPoints",[41]);
        Check(Result(Measured("powerFrequency0",49,1250,60,0)) == TestVerdict.Pass &&
            Result(Measured("powerFrequency3",600,2550,1,0),p with { Factory=true }) == TestVerdict.Pass &&
            Result(Measured("powerFrequency2",100,1600,60,0)) == TestVerdict.Indeterminate &&
            Result(Measured("powerFrequency2",380,3600,60,0)) == TestVerdict.Indeterminate &&
            Result(Measured("powerFrequency3",600,5090,60,1)) == TestVerdict.Fail, "power-frequency tiers");
        Check(Result(Measured("impulse1",900,6000,3,3,30,0)) == TestVerdict.Pass &&
            Result(Measured("impulse2",900,6000,3,3,30,0)) == TestVerdict.Indeterminate &&
            Result(Measured("impulse3",600,8000,3,3,29.99,0)) == TestVerdict.Indeterminate &&
            Result(Measured("impulse3",36000,145000,3,3,30,1)) == TestVerdict.Fail,"port-specific impulse tiers");
        Check(Result(Measured("surface",40,20,34,35,35,22,34,34,34,0,0)) == TestVerdict.Pass &&
            Result(Measured("surface",40,20,34,35,35,22,38,38,38,0,0)) == TestVerdict.Fail &&
            Result(Measured("surface",40,20,34,35,35,22,36,37,38,0,0)) == TestVerdict.Indeterminate,
            "two corrected directions, higher temperature and unstable data");
        Check(Result(Measured("winding",40,40,140,140,140,40,130,130,130,3,1)) == TestVerdict.Pass &&
            Result(Measured("winding",40,40,140,140,140,40,130,130,130,3,0)) == TestVerdict.Fail, "measurement method");
        Check(Result(Measured("cold",-40,16,-20,1,2,2,2,60)) == TestVerdict.Indeterminate &&
            Measured("hot",70,16,40,1,2,2,2,61).Read(p).Single(r => r.Name.EndsWith("记录周期")).Verdict == TestVerdict.Indeterminate &&
            Result(Measured("damp",48,2,.5,38,96)) == TestVerdict.Pass &&
            Result(Measured("cyclic",48,2,.49,40)) == TestVerdict.Fail &&
            Result(Measured("salt",2,22,4,3,2,0)) == TestVerdict.Pass, "environment report coverage");
        Check(Result(Measured("uv",0,0,1)) == TestVerdict.Fail &&
            Result(Measured("bracket",5,60,3,0,4)) == TestVerdict.Pass &&
            Result(Measured("bracket",5,60,3,0,3)) == TestVerdict.Indeterminate &&
            Result(Measured("stability",2000,10,250,0)) == TestVerdict.Pass &&
            Result(Measured("stability",1000,10,200,0)) == TestVerdict.Pass &&
            Result(Measured("stability",1000,10,200,1)) == TestVerdict.Fail, "mechanical evidence");
        var restored = RunPackage.Open(RunPackage.Publish(root,project)).Visual!;
        var a1 = p with { Category="A1" };
        var a2 = p with { Category="A2" };
        Check(Result(Measured("conductedAc",.5,56,46,0,20,0,0,0)) == TestVerdict.Pass &&
            Result(Measured("conductedAc",5,60,50,0,20,0,0,0)) == TestVerdict.Fail &&
            Result(Measured("conductedAc",.5,73,60,0,20,0,0,0),a1) == TestVerdict.Pass &&
            Result(Measured("conductedAc",5,87,75,0,75,0,0,0),a1) == TestVerdict.Fail &&
            Result(Measured("conductedAc",Math.Sqrt(150),81.49,70,0,75,0,0,0),a1) == TestVerdict.Pass &&
            Result(Measured("conductedAc",10,120,95,0,80,0,0,0),a1) == TestVerdict.Indeterminate &&
            Result(Measured("conductedAc",10,120,95,0,80,0,0,1),a1) == TestVerdict.Fail,"power bands and boundary frequencies");
        Check(Result(Measured("conductedDc",1,92,74,0,20,0),a1) == TestVerdict.Indeterminate &&
            Result(Measured("conductedDc",5,89,76,0,20,0),a1) == TestVerdict.Pass &&
            Result(Measured("conductedDc",30,74,64,2,90,0)) == TestVerdict.Pass &&
            Result(Measured("signalVoltage",.5,87,74,1),a1) == TestVerdict.Pass &&
            Result(Measured("signalCurrent",.15,40,30.1,1)) == TestVerdict.Fail,"conducted report units");
        Check(Result(Measured("radiated",230,40,0,1,1.2,1.5,50,0,0)) == TestVerdict.Pass &&
            Result(Measured("radiated",230,41,0,1,1.2,1.5,50,0,0)) == TestVerdict.Fail &&
            Result(Measured("radiated",230,40,0,1,1.2,1.501,50,0,0)) == TestVerdict.Indeterminate &&
            Result(Measured("protectionRadiated",230,40,0,0,2,1),a2) == TestVerdict.Pass &&
            Result(Measured("protectionConducted",.5,73,60,0),a2) == TestVerdict.Pass &&
            Result(Measured("immunity",2,2,0,0)) == TestVerdict.Pass &&
            Result(Measured("immunity",6,3,1,0)) == TestVerdict.Indeterminate &&
            Result(Measured("protectionImmunity",6,4,1,1),a2) == TestVerdict.Fail,"distance, criterion and subject of test");
        var run = VisualRun.Execute(root,restored,[new("A",p.Session.Serial)],default).GetAwaiter().GetResult();
        var html = File.ReadAllText(Path.Combine(run.Directory,"reports","A","summary.html"));
        Check(run.Results.Single().Verdict == TestVerdict.Fail && html.Contains("&lt;输出&gt;") && html.Contains("ABC&amp;DEF") &&
            html.Contains("0.10001 Ω") && html.Contains("专项报告"),"freeze and report measurements");
    }
}
