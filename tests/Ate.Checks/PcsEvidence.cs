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
        Check(PcsFinding.Overall(replay.Evaluate(PcsCatalog.Item(34), default)) == TestVerdict.Pass &&
            PcsFinding.Overall((replay with { Instruments = [] }).Evaluate(PcsCatalog.Item(34), default)) == TestVerdict.Indeterminate,
            "missing calibration blocks recorded verdict");
    }
}
