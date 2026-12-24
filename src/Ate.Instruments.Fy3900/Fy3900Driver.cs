using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SimpleSharp.Communication.Serial;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Instruments.Fy3900;

public enum ProIdentification { Unconfirmed, Reported, Configured }

public sealed record Fy3900Identity(string ReportedModel, int BandMHz, ProIdentification Pro);
public sealed record Fy3900Channel(bool Enabled, int WaveformCode, decimal FrequencyHz, decimal PeakToPeakV, decimal OffsetV);
public sealed record Fy3900Snapshot(Fy3900Identity Identity, Fy3900Channel Ch1, Fy3900Channel Ch2);

/// <summary>Read-only FY3900 driver. The caller supplies a serial or virtual byte service, never a command.</summary>
public static class Fy3900Driver
{
    public static CommunicationServiceProfile Serial(string port) =>
        CommunicationServiceProfile.Serial("fy3900", SerialTransportRegistration.RegisterSerialTransport,
            port, 115200, scpi: false, timeoutMs: 1500);

    public static async Task<Fy3900Snapshot> ReadAsync(CommunicationServiceProfile profile,
        string? configuredModel = null, CancellationToken token = default)
    {
        var expected = configuredModel == null ? null : Identify(configuredModel, ProIdentification.Configured);
        await using var scope = await OpenAsync(profile, token);
        return await new Fy3900Link(scope.Get<IByteExchangeService>("transport"), token).ReadAsync(expected);
    }

    internal static Task<TestServiceScope> OpenAsync(CommunicationServiceProfile profile, CancellationToken token)
    {
        var plan = TestRegistry.Create(new CommunicationServices(profile)).CompileServices(
            [new("transport", CommunicationServices.Bytes)],
            new Dictionary<string, string> { ["transport"] = "connection" }, [new("connection", profile.Provider)]);
        return plan.OpenAsync(token);
    }

    internal static Fy3900Identity Identify(string model, ProIdentification source)
    {
        var match = Regex.Match(model, @"\AFY3900( ?Pro)?-(05|10|15|20|30)M\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) throw new InvalidDataException("无法识别 FY3900 系列型号或频率档位。");
        return new(model, int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            match.Groups[1].Success ? source : ProIdentification.Unconfirmed);
    }
}

internal sealed class Fy3900Link(IByteExchangeService wire, CancellationToken token)
{
    internal async Task<Fy3900Snapshot> ReadAsync(Fy3900Identity? expected = null)
    {
        var identity = Fy3900Driver.Identify(await Query("UMO"), ProIdentification.Reported);
        if (expected != null)
        {
            if (expected.BandMHz != identity.BandMHz)
                throw new InvalidDataException($"配置型号 {expected.ReportedModel} 与设备回报 {identity.ReportedModel} 的频率档位不符。");
            if (identity.Pro == ProIdentification.Unconfirmed)
                identity = identity with { Pro = expected.Pro };
        }
        return new(identity, await Channel("RM"), await Channel("RF"));

        async Task<Fy3900Channel> Channel(string prefix)
        {
            bool enabled = await Number(prefix + "N") switch
            {
                0 => false, 255 => true,
                _ => throw new InvalidDataException($"{prefix}N 输出状态码无效。")
            };
            uint wave = await Number(prefix + "W");
            if (wave > 99) throw new InvalidDataException($"{prefix}W 波形码无效。");
            string hz = await Query(prefix + "F");
            if (hz.Length != 15 || hz[8] != '.' ||
                !decimal.TryParse(hz, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal frequency) ||
                frequency > identity.BandMHz * 1_000_000)
                throw new InvalidDataException($"{prefix}F 频率应答无效。");
            decimal amplitude = await Number(prefix + "A") / 10000m;
            // Negative offsets are transmitted as the unsigned decimal representation of a signed 32-bit value.
            decimal offset = unchecked((int)await Number(prefix + "O")) / 1000m;
            return new(enabled, (int)wave, frequency, amplitude, offset);
        }
    }

    internal async Task<uint> Number(string command, int paddingLimit = 3)
    {
        string value = await Query(command, paddingLimit);
        return value.Length <= 10 && uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n : throw new InvalidDataException($"{command} 的整数应答无效。");
    }

    internal async Task<string> Query(string command, int paddingLimit = 3)
    {
        try
        {
            await wire.WriteAsync(Encoding.ASCII.GetBytes(command + "\n"), token);
            // UMO can end in four LFs and channel queries in two. Read to the first LF only.
            // A later query may have to pass up to three empty lines, even across USB packets.
            // Every command here requires data. Never use this rule for empty write acknowledgements.
            for (int padding = 0; padding <= paddingLimit; padding++)
            {
                var line = await wire.ReadUntilAsync(10, 33, token);
                if (line.Length == 1) continue;
                if (line.AsSpan(0, line.Length - 1).ContainsAnyExceptInRange((byte)32, (byte)126))
                    throw new InvalidDataException($"{command} 应答含不可打印字符。");
                return Encoding.ASCII.GetString(line, 0, line.Length - 1);
            }
            throw new InvalidDataException($"{command} 应答空行过多。");
        }
        // The serial provider can report the timeout together with a session retirement error.
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is OperationCanceledException or AggregateException { InnerException: OperationCanceledException })
        {
            throw new TimeoutException($"{command} 查询超时，已终止本次读取。", error);
        }
    }
}
