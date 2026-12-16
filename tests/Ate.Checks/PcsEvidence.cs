using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static PcsPlan Laboratory()
    {
        var date = new DateOnly(2025,1,1);
        return new()
        {
            Session = new() { Inspector = "演示", Model = "PCS", Serial = "PCS-SAMPLE", Site = "模拟场地",
                Date = date, TemperatureC = 40, HumidityPercent = 75, PressureKpa = 86,
                Specification = "SIM-1", Procedure = "SIM-2", SafetyPlan = "SIM-3" },
            Instruments = PcsInstrument.Roles.Take(7).Select((role,i) => new PcsInstrument(role, "D", $"SIM-{i}", "TEST",
                date.AddYears(-1), date, .2, 10, 100, 20, .005)).ToArray()
        };
    }

    private static void EvidenceChecks(string root)
    {
        var lab = Laboratory();
        lab.Validate();
        CapabilityChecks(root,lab);
        Check(!lab.LabIssues([34,36]).Any(), "conditions on inclusive boundaries");
        Check((lab with { Session = lab.Session with { PublicGrid = true, PressureKpa = 107, TemperatureC = 40.1,
            HumidityPercent = 75.1 } }).LabIssues([34]).Count() == 4, "environment and grid evidence");
        var expired = lab with { Session = lab.Session with { Date = lab.Session.Date!.Value.AddDays(1) } };
        Check(expired.LabIssues([34]).Count() == lab.Instruments.Length, "certificate dates use execution date");
        Check((lab.Instruments[5] with { SampleKhz = 19.9 }).Issues(lab.Session.Date).Any(), "sampling rate");
        Check((lab.Instruments[3] with { BandwidthKhz = 99 }).Issues(lab.Session.Date).Any(), "sensor bandwidth");
        Reject(() => (lab with { Instruments = [..lab.Instruments, lab.Instruments[0]] }).Validate());
        var power = lab.SimulateMissing(34);
        var replay = power with { Cases = power.Cases.Select(c => c with { Capture = c.Capture! with { Source = "文件回放" } }).ToArray() };
        Check(PcsFinding.Overall(replay.Evaluate(PcsCatalog.Item(34), default)) == TestVerdict.Indeterminate, "needs manual evidence");
        PcsEvidence[] Verified(PcsPlan p, int n) => PcsCheck.For(n).Select(check =>
            new PcsEvidence(check.Id, PcsDecision.Pass, "示例观测", "TEST", "演示", "复核", lab.Session.Date!.Value,
                p.ReviewScope(n))).ToArray();
        replay = replay with { Evidence = Verified(replay,34) };
        Check(PcsFinding.Overall(replay.Evaluate(PcsCatalog.Item(34), default)) == TestVerdict.Pass &&
            PcsFinding.Overall((replay with { Instruments = [] }).Evaluate(PcsCatalog.Item(34), default)) == TestVerdict.Indeterminate,
            "missing calibration blocks recorded verdict");
        Check(PcsCatalog.All.All(i => PcsCheck.For(i.Number).Length > 0), "checklist coverage");
        var records = Verified(lab, 1);
        string photo = Path.Combine(root, "observation.txt");
        File.WriteAllText(photo, "external observation");
        var attachment = PcsAttachment.Read(photo);
        File.Delete(photo);
        records[0] = records[0] with { Attachment = attachment };
        var checkedPlan = lab with { Evidence = records };
        var project = checkedPlan.Create("Checked", [1]);
        var frozen = Ate.RunPackage.Open(Ate.RunPackage.Publish(root, project)).Visual!;
        Check(Simulate(root, frozen).Verdict == TestVerdict.Pass, "checked report");
        frozen.Pcs!.Evidence[0].Attachment!.Export(photo);
        Check(File.ReadAllText(photo) == "external observation", "archived attachment");
        Reject(() => (attachment with { Content = [1,2,3] }).Validate());
        Reject(() => (checkedPlan with { Evidence = [records[0],records[0]] }).Validate());
        Reject(() => (records[0] with { Inspector = "" }).Validate());
        TestVerdict Reviewed(PcsPlan p) => PcsFinding.Overall(p.Evaluate(PcsCatalog.Item(1), default));
        Check(Reviewed(checkedPlan with { Evidence = records[1..] }) == TestVerdict.Indeterminate, "missing checks");
        Check(Reviewed(checkedPlan with { RatedA = 100 }) == TestVerdict.Indeterminate, "stale basis");
        Check(Reviewed(checkedPlan with { Evidence = [records[0] with { Decision = PcsDecision.Fail }, ..records[1..]] })
            == TestVerdict.Fail, "failed checks");
        Check((replay with { Cases = [replay.Cases[0] with { Rules = [new("avg", "Pac", PcsStatistic.Mean, 0, 200)] },
            ..replay.Cases[1..]] }).ReviewScope(34) != replay.ReviewScope(34), "rules affect scope");
        Check(replay.ReviewScope(34) != replay.ReviewScope(35), "item in scope");
        var modified = replay with { Cases = replay.Cases[1..] };
        Check(PcsFinding.Overall((modified with { Evidence = Verified(modified, 34) }).Evaluate(PcsCatalog.Item(34), default)) ==
            TestVerdict.Indeterminate, "manual review cannot fill missing data");
    }
}
