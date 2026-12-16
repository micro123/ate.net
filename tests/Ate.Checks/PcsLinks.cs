using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Ate.Visual;
using Microsoft.Win32.SafeHandles;
using SimpleSharp.Communication;

internal static partial class VisualChecks
{
    private sealed class Fragments(byte[] data) : IByteStream
    {
        public ByteStreamStatus Status => new(true,true,null,null);
        private int _index;
        internal byte[] Sent = [];
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
        {
            if (_index == data.Length) return new(0);
            buffer.Span[0] = data[_index++];
            return new(1);
        }
        public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token)
        {
            Sent = buffer.ToArray();
            return ValueTask.CompletedTask;
        }
    }

    [DllImport("libc", EntryPoint="openpty", SetLastError=true)]
    private static extern int OpenPty(out int master, out int slave, byte[] name, nint term, nint size);

    private static async Task PcsLinks()
    {
        var p = new PcsPlan();
        var c = new PcsCase("meter", 21, "测量", 0, 0, 200, 200, [])
            { Input = new(PcsProtocol.ModbusRtu, [new("THD",0,Scale: .01), new("Run",1,"Bit",Bit:3)]) { Function = 3, SerialMode = "8N1" } };
        var rtu = new PcsModbus(c.Input);
        byte[] request = Convert.FromHexString("010300000002C40B");
        Check(rtu.Request(1).SequenceEqual(request), "RTU CRC reference");
        byte[] resp = [1,3,4,1,44,0,8,0,0];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(resp.AsSpan(7), PcsModbus.Crc(resp.AsSpan(0,7)));
        var fake = new Fragments(resp);
        Check((await rtu.Read(fake, 0, default)).SequenceEqual([300.0, 1]) && fake.Sent.SequenceEqual(request), "RTU read fragments");
        void Malformed(PcsModbus bus, byte[] bytes) => Reject(() => bus.Read(new Fragments(bytes), 1, default).AsTask().GetAwaiter().GetResult());
        Malformed(rtu, [..resp[..7],0,0]);
        Malformed(rtu, resp[..6]);
        Malformed(rtu, Convert.FromHexString("018302C0F1"));
        if (OperatingSystem.IsLinux())
        {
            var name = new byte[256];
            Check(OpenPty(out int m, out int s, name, 0, 0) == 0, "local virtual serial pair");
            using var master = new FileStream(new SafeFileHandle(m,true), FileAccess.ReadWrite, 1);
            using var slave = new SafeFileHandle(s, true);
            string path = Encoding.UTF8.GetString(name, 0, Array.IndexOf(name,(byte)0));
            var read = PcsDevice.Acquire(p, c, path, 0, default);
            var received = new byte[8];
            var incoming = master.ReadExactlyAsync(received).AsTask();
            await Task.WhenAny(incoming, read).WaitAsync(TimeSpan.FromSeconds(5));
            if (read.IsCompleted) await read;
            await incoming;
            Check(received.SequenceEqual(request), "serial request");
            await master.WriteAsync(resp);
            var result = await read.WaitAsync(TimeSpan.FromSeconds(5));
            Check(result.Source == "回环" && result.Unpack(c).Channel("THD")[0] == 3, "pseudo terminal RTU");
        }
        c = c with { Input = c.Input with { Protocol = PcsProtocol.ModbusTcp, Function = 4 } };
        var tcp = new PcsModbus(c.Input);
        byte[] reply = Convert.FromHexString("000100000007010404012C0008");
        foreach (int index in new[] { 0,3,5,6,7,8 })
        {
            var wrong = reply.ToArray();
            wrong[index]++;
            Malformed(tcp, wrong);
        }
        Malformed(tcp, Convert.FromHexString("000100000003018402"));
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Task<PcsCapture> Acquire(PcsCase condition, CancellationToken token) =>
            PcsDevice.Acquire(p, condition, "127.0.0.1", port, token);
        var task = Acquire(c, stop.Token);
        using (var peer = await listener.AcceptTcpClientAsync(stop.Token))
        {
            var link = peer.GetStream();
            byte[] bytes = new byte[12];
            await link.ReadExactlyAsync(bytes, stop.Token);
            Check(Convert.ToHexString(bytes) == "000100000006010400000002", "Modbus TCP request");
            await link.WriteAsync(reply, stop.Token);
            var cap = await task;
            Check(cap.Source == "回环" && cap.Unpack(c).Channel("Run").Single() == 1, "Modbus TCP sample");
            Check(await link.ReadAsync(bytes, stop.Token) == 0, "retire after success");
        }
        c = c with
        {
            Item = 6, DurationMs = 400, PeriodMs = 100,
            Input = new(PcsProtocol.TimedTcp, [new("Pac",1),new("Run",0)]) { Trigger = PcsTrigger.Rising,
                TriggerChannel = "Run", Threshold = 1, Before = 1 }
        };
        var progress = new List<PcsProgress>();
        task = PcsDevice.Acquire(p, c, "127.0.0.1", port, stop.Token, progress.Add);
        using (var peer = await listener.AcceptTcpClientAsync(stop.Token))
        {
            var link = peer.GetStream();
            await link.WriteAsync("0,0,0\n100,0,1\r\n200,"u8.ToArray(), stop.Token);
            await link.WriteAsync("1,2\n300,1,3\n400,1,4\n"u8.ToArray(), stop.Token);
            var cap = await task;
            Check(cap.Source == "回环" && cap.StartMs == 100 && cap.Unpack(c).Channel("Pac").SequenceEqual([1.0,2,3,4]) &&
                progress.First().Triggered == false && progress.Last().Stored == 4, "timestamped stream and progress");
            Check(await link.ReadAsync(new byte[1], stop.Token) == 0, "passive protocol sends nothing");
        }
        foreach (var invalid in new[] { "0,1,1", "0,1,4a\n", "0,1\n", "1,,2\n", "12,NaN,123\n", new string('1',8200) })
            Reject(() => PcsRecorder.Record(p, c, "回环", PcsDevice.TimedStream(new Fragments(Encoding.UTF8.GetBytes(invalid)), c.Input),
                stop.Token).GetAwaiter().GetResult());
        foreach (bool cancel in new[] { false, true })
        {
            using var abort = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            task = Acquire(c with { Input = c.Input with { ReplyMs = 250 } }, abort.Token);
            using var peer = await listener.AcceptTcpClientAsync(stop.Token);
            if (cancel) abort.Cancel();
            try { await task; throw new Exception("incomplete input accepted"); }
            catch (TimeoutException) when (!cancel) { }
            catch (OperationCanceledException) when (cancel && !stop.IsCancellationRequested) { }
            Check(await peer.GetStream().ReadAsync(new byte[1], stop.Token) == 0, "retire after abort");
        }
    }
}
