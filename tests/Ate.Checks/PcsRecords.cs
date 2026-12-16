using Ate;
using Ate.Visual;
using System.IO.Compression;
using System.Security.Cryptography;

internal static partial class VisualChecks
{
    private static void SyncRecords(string root)
    {
        CheckRecordingBlocks();
        var profile = new PcsPlan();
        var row = new PcsCase("CH_MAX", 34, "充电", 900, 100, 800, 200,
            [new(100, 40, 200), new(400, 100)]) { Initial = 20 };
        string path = Path.Combine(root, "capture.csv");
        const string valid = "t,AC,DC,辅助\n1,100000,-95,1\n1.2,101000,-96,1\n1.4,101000,-97,1\n1.6,100000,-96,1\n";
        PcsMapping[] maps = [new("DC", "Pdc", "kW", -1), new("AC", "Pac", "W"), new("辅助", "Paux", "kW")];
        PcsCapture Parse(string csv, PcsMapping[]? mapping = null)
        {
            File.WriteAllText(path, csv);
            return PcsCsv.Import(profile, row, path, "t", "s", "shared", mapping ?? maps);
        }
        var capture = Parse(valid);
        var bytes = File.ReadAllBytes(path);
        Check(capture.SourceHash == Convert.ToHexString(SHA256.HashData(bytes)) && capture.StartMs == 1000 &&
            capture is { TimeColumn: "t", TimeUnit: "s" }, "raw fingerprint");
        var data = capture.Unpack(row);
        Check(PcsSeries.Mean(data.Window("Pdc")) == 96 && PcsSeries.Mean(data.Window("Pac", 200, 600)) == 101 &&
            row.Setpoint(80) == 20 && row.Setpoint(200) == 30 && row.Setpoint(400) == 100, "time base and mapping");
        Reject(() => data.Channel("Vac"));
        Reject(() => data.Window("Pdc", 800));
        Reject(() => Parse(valid.Replace("1.2,", "1.4,")));
        Reject(() => Parse(valid.Replace("1.6,", "1.6007,")));
        Reject(() => Parse(valid.Replace("-95,", "NaN,")));
        Reject(() => Parse(valid.Replace("1.6,100000,-96,1\n", "")));
        Reject(() => Parse(valid + "1.8,0,0,0\n"));
        Reject(() => Parse(valid, [maps[0], maps[0]]));
        Reject(() => Parse(valid, [maps[1] with { Unit = "kV" }]));
        Reject(() => Parse(valid.Replace("t,AC", "AC,AC")));
        var condition = row with { Capture = capture };
        profile = profile with { Cases = [condition] };
        var project = profile.Create("Captured", [34]);
        Reject(() => (profile with { RatedKW = 5 }).Validate());
        Reject(() => (profile with { Cases = [condition with { Level = 20 }] }).Validate());
        Reject(() => (profile with { Cases = [condition, condition] }).Validate());
        Reject(() => (profile with { Cases = [condition with { Capture = capture with { Data = [0] } }] }).Validate());
        Reject(() => (row with { Events = [new(100, 10, 300), new(200, 90)] }).Validate(profile));
        string output = Path.Combine(root, "normalized.csv");
        PcsCsv.Export(output, condition);
        var copy = PcsCsv.Import(profile, row, output, "time_ms", "ms", "copy",
            [new("Pdc", "Pdc", "kW"), new("Pac", "Pac", "kW")]);
        Check(copy.Unpack(row).Channel("Pdc").SequenceEqual(data.Channel("Pdc")), "csv roundtrip");
        var package = RunPackage.Publish(root, project);
        File.Delete(path);
        File.Delete(output);
        var frozen = RunPackage.Open(package).Visual!;
        Check(frozen.Pcs!.Cases[0].Capture!.Unpack(row).Channel("Pac").SequenceEqual(data.Channel("Pac")), "self-contained replay");
        var visual = frozen with { Blocks = [
            new("p", BlockKind.Channel, "有功功率", Unit: "kW", Values: "CH_MAX/Pdc"),
            new("win", BlockKind.Window, "窗口", Input: "p", Low: 200, High: 600, Unit: "kW"),
            new("mean", BlockKind.Mean, "均值", Input: "win", Unit: "kW"),
            new("out", BlockKind.Report, "功率", Input: "mean", Unit: "kW")
        ] };
        var preview = Signals.Preview(visual, visual.Blocks[2])!;
        Check(preview.PeriodMs == 200 && preview.StartMs == 200 && preview.Values.Length == 2 &&
            Ate.Scripts.ScriptBench.Readings(Simulate(root, visual)).Single().Value == 96.5, "window preview and run");
        Reject(() => (visual with { Pcs = new() }).Validate());
    }

    private static void CheckRecordingBlocks()
    {
        var project = PcsExamples.Power();
        var plan = project.Pcs!;
        var row = plan.Cases[0];
        var capture = row.Capture!;
        int length = capture.Mapping.Length * row.Count;
        PcsCapture Payload(int n, double last)
        {
            using var data = new MemoryStream();
            using (var zip = new ZLibStream(data, CompressionLevel.Fastest, true))
            using (var writer = new BinaryWriter(zip))
            {
                for (int i = 0; i < n - 1; ++i) writer.Write(i + .5);
                writer.Write(last);
            }
            byte[] bytes = data.ToArray();
            return capture with { Data = bytes, Checksum = Convert.ToHexString(SHA256.HashData(bytes)) };
        }
        var valid = Payload(length,-1.5);
        var read = valid.Unpack(row);
        Check(read.Channel(capture.Mapping[0].Channel)[1024] == 1024.5 &&
            read.Channel(capture.Mapping[1].Channel)[0] == row.Count + .5 &&
            read.Channel(capture.Mapping[^1].Channel)[^1] == -1.5, "block and channel boundaries");
        foreach (var bad in new[] { Payload(length - 1,0), Payload(length + 1,0),
                     Payload(length,double.NaN), Payload(length,double.PositiveInfinity) })
        {
            var changed = project with { Pcs = plan with { Cases = [row with { Capture = bad }] } };
            changed.Validate();
            Reject(() => VisualRun.Check(changed));
            Reject(() => bad.Unpack(row));
        }
        using var cancel = new CancellationTokenSource();
        int count = 0;
        try
        {
            VisualRun.Check(project, cancel.Token, (_,i) => { count = i; cancel.Cancel(); });
            throw new Exception("expected check cancellation");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested && count == 1) { }
    }
}
