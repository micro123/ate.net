using Ate;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void RecorderChecks(string root)
    {
        CanRecordings(root);
        PcsInput input = new(PcsProtocol.TimedTcp, [new("Run", 0), new("Pac", 1, Scale: -.5, Offset: 3)])
        {
            Trigger = PcsTrigger.Rising, TriggerChannel = "Run", Threshold = 1, Before = 2, TolerancePercent = 1
        };
        var c = new PcsCase("rec", 6, "联调", 0, 0, 50, 10, []) { Input = input };
        var plan = new PcsPlan();
        static async IAsyncEnumerable<PcsFrame> Frames(int total, double offset = 0)
        {
            await Task.Yield();
            double[] reused = [0,0];
            for (int i = 0; i < total; i++)
            {
                reused[0] = i < 5 ? 0 : 1;
                reused[1] = i;
                yield return new(100 + i * 10 + (i == 6 ? offset : 0), reused);
            }
        }
        PcsCapture Record(PcsCase test, int n = 20, double jump = 0, CancellationToken token = default) =>
            PcsRecorder.Record(plan, test, "回环", Frames(n, jump), token).GetAwaiter().GetResult();
        var cap = Record(c, jump: .0625);
        Check(cap is { Timing.MaxErrorMs: .0625, StartMs: 130 } &&
            cap.Unpack(c).Channel("Pac").SequenceEqual([1.5, 1, .5, 0, -.5]), "pretrigger ring and source buffer reuse");
        var data = c with { Capture = cap };
        var channel = MeasurementBook.Channels(data, default).Single(s => s.Title == "Pac");
        Check(channel.Position(0) == 130 && channel.Position(3) == 160.0625 && channel[0] == 1.5 &&
            channel.State(0) == ReadingState.Unrated && channel.WithBand(new(0,1)).Position(3) == 160.0625,
            "monitor keeps actual timestamps and normalized values");
        var project = (plan with { Cases = [data] }).Create("Recorded", [6]);
        var frozen = RunPackage.Open(RunPackage.Publish(root, project)).Visual!.Pcs!;
        Check(frozen.Cases.Single().Capture!.Timing!.Recipe == input.Digest() &&
            frozen.Evaluate(PcsCatalog.Item(6), default).Any(f => f.Verdict == TestVerdict.Indeterminate &&
                f.Text.Contains("回环")), "replay preserves source and review boundary");
        Reject(() => (data with { Input = input with { Before = 1 } }).Validate(plan));
        Reject(() => (data with { Capture = cap with { Timing = cap.Timing! with { Times = [1] } } }).Validate(plan));
        Reject(() => Record(data));
        Reject(() => Record(c, 4));
        Reject(() => Record(c, 6));
        Reject(() => Record(c, jump: 10));
        Reject(() => Record(c, jump: double.NaN));
        Reject(() => Record(c with { Input = input with { Trigger = PcsTrigger.Falling } }));
        Reject(() => Record(c with { Input = input with { TriggerChannel = "F" } }));
        Reject(() => Record(c with { Input = input with { Points = [new("Run", 1), new("Pac", 1)] } }));
        Reject(() => Record(c with { Input = input with { Before = c.Count } }));
        Reject(() => Record(c with { Input = input with { Protocol = PcsProtocol.ModbusRtu, Function = 6 } }));
        Reject(() => Record(c with { Input = input with { Protocol = PcsProtocol.ModbusTcp, Points = [new("Run",0), new("Pac",125)] } }));
        Reject(() => Record(c with { Input = input with { Protocol = PcsProtocol.SocketCan, Points = [new("Run",7)] } }));
        try { Record(c, token: new(true)); throw new Exception("cancelled recorder wrote data"); }
        catch (OperationCanceledException) { }
        Check(new PcsPoint("Pac",0,"I16").Decode([255,254]) == -2 &&
              new PcsPoint("Pac",0,"I32","DCBA").Decode([254,255,255,255]) == -2 &&
              new PcsPoint("Pac",0,"F32","CDAB").Decode([0,0,63,128]) == 1 &&
              new PcsPoint("Pac",0,"U32","BADC").Decode([0,0,4,0]) == 4 &&
              new PcsPoint("Run",0,"Bit", Bit: 7).Decode([1,128]) == 1, "register byte order, bit and types");
    }

    private static void CanRecordings(string root)
    {
        var row = new PcsCase("CAN",7,"遥测",0,0,40,20,[])
        {
            Input = new(PcsProtocol.SocketCan, [
                new("Run",0,"Bit",CanId:0x080,Bit:1), new("Pac",2,"I16","BADC",Scale:.1,CanId:0x080),
                new("Vdc",0,CanId:0x080,Extended:true)]) { TolerancePercent = 10 }
        };
        const string log = """
            (90.0000) can1 080#0010
            (90.0001) can0 081#FF
            (90.0005) can0 080#0002CEFF
            (90.0010) can0 00000080#0258
            (90.0205) can0 00000080#025A
            (90.0210) can0 080#00000A00
            """;
        string file = Path.Combine(root,"sample-can.log");
        PcsCapture Replay(string text)
        {
            File.WriteAllText(file,text);
            return PcsCan.Replay(new(),row,file,"can0",default).GetAwaiter().GetResult();
        }
        var cap = Replay(log);
        var trace = cap.Unpack(row);
        Check(cap.Source == "文件回放" && trace.Channel("Run").SequenceEqual([1d,0]) &&
            trace.Channel("Pac").SequenceEqual([-5d,1]) && trace.Channel("Vdc").SequenceEqual([600d,602]),
            "CAN shared frame, two identifier widths and receive time");
        Reject(() => Replay(log.Replace("90.0010","90.0045")));
        Reject(() => Replay(log.Replace("90.0010) can0","90.0010) can1")));
        Reject(() => Replay(log.Replace("0258","R")));
        Reject(() => Replay(log.Replace("0002CEFF","0101")));
        Reject(() => Replay(log.Replace("0002CEFF","010203040506070809")));
        Reject(() => Replay(log.Replace("00000080#0258","080#00020000")));
    }
}
