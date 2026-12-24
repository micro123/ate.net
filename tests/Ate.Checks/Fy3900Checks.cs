using System.Text;
using Ate.Instruments.Fy3900;
using SimpleSharp.Communication.Simulation;
using SimpleSharp.TestEngine.Communication;

internal static partial class StationChecks
{
    internal static async Task Fy3900Readback()
    {
        // The second channel deliberately differs so that cross-channel replies cannot pass.
        (string Command, string Reply)[] frames =
        [
            ("UMO", "FY3900-30M\n\n\n\n"),
            ("RMN", "255\n\n"), ("RMW", "0\n\n"), ("RMF", "00010000.000000\n\n"),
            ("RMA", "50000\n\n"), ("RMO", "0\n\n"),
            ("RFN", "0000000000\n\n"), ("RFW", "1\n\n"), ("RFF", "00000123.000456\n\n"),
            ("RFA", "12500\n\n"), ("RFO", "4294961173\n\n")
        ];
        int sent = 0;
        async Task<Fy3900Snapshot> Read(string? configured = null, string? replace = null, string? reply = null,
            bool single = false, bool disconnect = false, int timeout = 500)
        {
            sent = 0;
            var uart = new ByteSimulator(SimulatedRequests.EachWrite(), (request, _) =>
            {
                var (command, text) = frames[sent++];
                Check(request.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(command + "\n")), "FY3900 request " + command);
                if (single) text = text.TrimEnd('\n') + "\n";
                if (command == replace) text = reply!;
                return ValueTask.FromResult(new SimulatedReply(Encoding.ASCII.GetBytes(text),
                    SegmentBytes: 1, Disconnect: command == replace && disconnect));
            });
            var profile = CommunicationServiceProfile.VirtualUart("fy3900", "readback",
                () => uart.CreateStream(maximumReadBytes: 1), false, timeout);
            return await Fy3900Driver.ReadAsync(profile, configured);
        }

        var state = await Read();
        Check(sent == frames.Length && state.Identity == new Fy3900Identity("FY3900-30M", 30, ProIdentification.Unconfirmed) &&
            state.Ch1 == new Fy3900Channel(true, 0, 10000m, 5m, 0m) &&
            state.Ch2 == new Fy3900Channel(false, 1, 123.000456m, 1.25m, -6.123m), "FY3900 segmented LF and units");
        var pro = await Read("FY3900Pro-30M", single: true);
        Check(pro.Identity == state.Identity with { Pro = ProIdentification.Configured } &&
            pro.Ch1 == state.Ch1 && pro.Ch2 == state.Ch2, "FY3900 explicit Pro retains the UMO reply");
        var reported = await Read(replace: "UMO", reply: "FY3900 Pro-20M\n");
        Check(reported.Identity == new Fy3900Identity("FY3900 Pro-20M", 20, ProIdentification.Reported),
            "FY3900 explicit Pro reply");
        Check((await Read(replace: "RFN", reply: "0000000255\n\n")).Ch2.Enabled, "FY3900 padded status");
        try { await Read("FY3900-not-a-model"); throw new Exception("Invalid configuration"); }
        catch (InvalidDataException) { Check(sent == 0, "FY3900 validate before sending UMO"); }

        async Task Invalid(string command, string reply, string? configured = null)
        {
            try { await Read(configured, command, reply); }
            catch (InvalidDataException)
            {
                Check(sent == Array.FindIndex(frames, f => f.Command == command) + 1, "FY3900 stop at " + command);
                return;
            }
            throw new Exception("Unexpected FY3900 reply accepted for " + command);
        }
        await Invalid("UMO", "FY3900-30M\n", "FY3900Pro-20M");
        await Invalid("UMO", "FY3900-30M-other\n");
        await Invalid("UMO", new string('x', 33) + "\n");
        await Invalid("RMN", "\n255\n");
        await Invalid("RMN", "1\n");
        await Invalid("RMW", "0\t\n");
        await Invalid("RMF", "00010000.00000\n");
        await Invalid("RMF", "30000000.000001\n");
        await Invalid("RFA", "12500 extra\n");
        await Invalid("RFO", "4294967296\n");
        try { await Read(replace: "RMF", reply: "00010000.000000", disconnect: true); throw new Exception("Truncated reply"); }
        catch (EndOfStreamException) { Check(sent == 4, "FY3900 no retry on EOF"); }
        try { await Read(replace: "RMN", reply: "", timeout: 100); throw new Exception("Missing reply"); }
        catch (TimeoutException e) { Check(sent == 2 && e.Message.Contains("RMN"), "FY3900 no retry on timeout"); }
        Check(await Read() == state, "FY3900 clean reopen after failed sessions");
        Console.WriteLine("FY3900 · virtual serial · LF padding, dual readback, model selection, malformed replies and retirement passed");
    }
}
