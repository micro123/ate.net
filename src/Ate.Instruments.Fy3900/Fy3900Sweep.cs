using System.Globalization;
using System.Text;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Instruments.Fy3900;

public enum Shape { Sine, Rectangle }

public sealed record SignalSetting(Shape Wave, int Hertz, decimal Vpp)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Wave) || Hertz is < 5000 or > 20000 ||
            Vpp is < 2 or > 5 || Vpp != decimal.Round(Vpp, 3))
            throw new InvalidDataException("直连测试只允许正弦、矩形，5 至 20 kHz 和 2 至 5 Vpp（1 mV 步进）。");
    }
}

public sealed record SignalPair(SignalSetting Afg1, SignalSetting Afg2)
{
    public void Validate()
    {
        if (Afg1 == null || Afg2 == null) throw new InvalidDataException("需要双路设定。");
        Afg1.Validate();
        Afg2.Validate();
    }
}

public sealed record Fy3900Panel(Fy3900Snapshot Output, decimal Duty1, decimal Duty2, decimal Phase1, decimal Phase2)
{
    public SignalPair Settings => new(Setting(Output.Ch1), Setting(Output.Ch2));

    private static SignalSetting Setting(Fy3900Channel channel)
    {
        if (channel.OffsetV != 0 || !channel.Enabled || !decimal.IsInteger(channel.FrequencyHz))
            throw new InvalidDataException("直连前请核对两路输出已开启、零偏置、频率为整数 Hz。");
        return new((Shape)channel.WaveformCode, (int)channel.FrequencyHz, channel.PeakToPeakV);
    }
}

/// <summary>Exclusive dual-channel exercise. Only the typed settings below can reach the instrument.</summary>
public static class Fy3900Sweep
{
    private static async Task<Fy3900Panel> ReadPanel(Fy3900Link link)
    {
        var pair = await link.ReadAsync();
        for (int i = 0; i < 5; i++)
            if (await link.Number("RSA" + i) != 0) throw new InvalidDataException("请在面板关闭两路参数同步。");
        return new(pair, await link.Number("RMD") / 1000m, await link.Number("RFD") / 1000m,
            await link.Number("RMP") / 1000m, await link.Number("RFP") / 1000m);
    }

    public static async Task<Fy3900Panel> InspectAsync(CommunicationServiceProfile profile, CancellationToken token)
    {
        await using var owner = await Fy3900Driver.OpenAsync(profile, token);
        return await ReadPanel(new(owner.Get<IByteExchangeService>("transport"), token));
    }

    public static async Task<Fy3900Panel> RunAsync(CommunicationServiceProfile profile, Fy3900Panel initial,
        IReadOnlyList<SignalPair> groups, Func<int, Fy3900Panel, CancellationToken, Task> measure, CancellationToken token)
    {
        var planned = groups.ToArray();
        if (planned.Length is < 1 or > 8) throw new InvalidDataException("需要 1 至 8 组信号。");
        foreach (var pair in planned) pair.Validate();
        await using var session = await BeginAsync(profile, initial, token);
        try
        {
            for (int i = 0; i < planned.Length; i++)
                await measure(i, await session.ApplyAsync(planned[i], token), token);
            return await session.RestoreAsync(token);
        }
        catch (Exception error) when (session.Modified)
        {
            await session.ShutdownAsync();
            throw new IOException("两路已关闭并回读确认。 " + error.Message, error);
        }
    }

    public static async Task<OutputSession> BeginAsync(CommunicationServiceProfile profile, Fy3900Panel initial, CancellationToken token)
    {
        initial.Settings.Validate();
        if (initial.Duty1 is < 10 or > 90 || initial.Duty2 is < 10 or > 90)
            throw new InvalidDataException("直连矩形波测试要求占空比设定在 10% 至 90% 之间。");
        var owner = await Fy3900Driver.OpenAsync(profile, token);
        try
        {
            if (await ReadPanel(new(owner.Get<IByteExchangeService>("transport"), token)) != initial)
                throw new InvalidDataException("预检后信号源状态已变化，未开始切换。");
            return new(profile, initial, owner);
        }
        catch { await owner.DisposeAsync(); throw; }
    }

    // One exclusive transport for the whole debug session including operator pauses.
    public sealed class OutputSession : IAsyncDisposable
    {
        private readonly CommunicationServiceProfile _profile;
        private readonly Fy3900Panel _initial;
        private TestServiceScope? _owner;
        private Fy3900Panel _expected;
        public bool Modified { get; private set; }
        private bool _retired;

        internal OutputSession(CommunicationServiceProfile profile, Fy3900Panel initial, TestServiceScope owner)
        {
            _profile = profile;
            _expected = _initial = initial;
            _owner = owner;
        }

        public async Task<Fy3900Panel> ApplyAsync(SignalPair pair, CancellationToken token, Action? dispatch = null)
        {
            ObjectDisposedException.ThrowIf(_owner == null || _retired, this);
            pair.Validate();
            token.ThrowIfCancellationRequested();
            var initial = _initial;
            var wire = _owner.Get<IByteExchangeService>("transport");
            var link = new Fy3900Link(wire, token);
            if (await ReadPanel(link) != _expected)
                throw new InvalidDataException("信号源面板已变化，停止切换。");
            async Task Write(string key, string value, string expected)
            {
                token.ThrowIfCancellationRequested();
                dispatch?.Invoke();
                Modified = true;
                await Set(wire, link, key, value, expected, token);
            }
            await Write("MN", "0", "0");
            await Write("FN", "0", "0");
            await Configure("M", pair.Afg1);
            await Configure("F", pair.Afg2);
            var target = initial with { Output = new(initial.Output.Identity,
                Channel(pair.Afg1, false), Channel(pair.Afg2, false)) };
            if (await ReadPanel(link) != target)
                throw new InvalidDataException("波形、频率、幅度、偏置、占空比或相位不符，禁止开启输出。");
            await Write("MN", "1", "255");
            await Write("FN", "1", "255");
            var actual = await ReadPanel(link);
            if (actual != (target with { Output = new(initial.Output.Identity, Channel(pair.Afg1, true), Channel(pair.Afg2, true)) }))
                throw new InvalidDataException("开启输出后回读与设定不符。");
            return _expected = actual;

            static Fy3900Channel Channel(SignalSetting setting, bool enabled) =>
                new(enabled, (int)setting.Wave, setting.Hertz, setting.Vpp, 0);

            async Task Configure(string prefix, SignalSetting value)
            {
                string shape = ((int)value.Wave).ToString(CultureInfo.InvariantCulture);
                string hz = value.Hertz.ToString("00000000.000000", CultureInfo.InvariantCulture);
                await Write(prefix + "W", shape, shape);
                await Write(prefix + "F", hz, hz);
                await Write(prefix + "A", value.Vpp.ToString("0.000", CultureInfo.InvariantCulture),
                    (value.Vpp * 10000).ToString("0", CultureInfo.InvariantCulture));
            }
        }

        public async Task<Fy3900Panel> RestoreAsync(CancellationToken token, Action? dispatch = null)
        {
            if (Modified && await ApplyAsync(_initial.Settings, token, dispatch) != _initial)
                throw new InvalidDataException("恢复后的信号源设置与初始快照不符。");
            Modified = false;
            _retired = true;
            return _initial;
        }

        public async Task ShutdownAsync()
        {
            _retired = true;
            if (!Modified) return;
            // A cancelled or timed-out byte service is retired. Never reuse it for shutdown.
            var failures = new List<string>();
            try { await CloseAsync(); }
            catch (Exception error) { failures.Add("释放端口 " + error.Message); }
            foreach (string key in new[] { "MN", "FN" })
            {
                try
                {
                    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    await using var owner = await Fy3900Driver.OpenAsync(_profile, stop.Token);
                    var wire = owner.Get<IByteExchangeService>("transport");
                    var link = new Fy3900Link(wire, stop.Token);
                    if (await link.Query("UMO") != _initial.Output.Identity.ReportedModel)
                        throw new InvalidDataException("信号源型号变化");
                    await Set(wire, link, key, "0", "0", stop.Token);
                }
                catch (Exception failure) { failures.Add(key + " " + failure.Message); }
            }
            Modified = false;
            if (failures.Count != 0)
                throw new IOException("无法确认输出已关闭，请立即检查面板。" + string.Join(" ", failures));
        }

        private async ValueTask CloseAsync()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } owner) await owner.DisposeAsync();
        }

        public async ValueTask DisposeAsync()
        {
            try { if (Modified) await ShutdownAsync(); }
            finally { await CloseAsync(); }
        }
    }

    private static async Task Set(IByteExchangeService wire, Fy3900Link link, string key,
        string value, string expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await wire.WriteAsync(Encoding.ASCII.GetBytes("W" + key + value + "\n"), token);
        // An LF can belong to the previous response. Verify state by a typed query after every write.
        await Task.Delay(50, token);
        string actual = await link.Query("R" + key, paddingLimit: 8);
        if (actual != expected)
            throw new InvalidDataException($"W{key} 回读不符，期望 {expected}，实际 {actual}。");
    }
}
