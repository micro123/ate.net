using System.IO.Compression;
using System.Security.Cryptography;

namespace Ate.Visual;

public sealed record PcsTimingLog(string Recipe, DateTimeOffset Started, byte[] Times, string Hash, double MaxErrorMs)
{
    internal void Validate(PcsCase c, PcsCapture capture)
    {
        if (c.Input == null || c.Input.Digest() != Recipe || !capture.Mapping.SequenceEqual(c.Input.Maps()) ||
            capture.Clock != c.Input.TimeBase || capture.TimeUnit != "ms" ||
            Times is not { Length: > 0 } || Hash != Convert.ToHexString(SHA256.HashData(Times)) ||
            !double.IsFinite(MaxErrorMs) || MaxErrorMs < 0)
            throw new InvalidDataException("原始时间戳、点表或采集参数已变更");
    }

    internal void CheckSamples(PcsCase c, double start, CancellationToken token, Action<int,double>? visit = null)
    {
        using var input = new ZLibStream(new MemoryStream(Times, false), CompressionMode.Decompress);
        using var reader = new BinaryReader(input);
        double max = 0;
        try
        {
            for (int i = 0; i < c.Count; i++)
            {
                if (i % 4096 == 0) token.ThrowIfCancellationRequested();
                double time = reader.ReadDouble();
                double error = Math.Abs((time - start) - i * c.PeriodMs);
                if (!double.IsFinite(time) || i == 0 && time != start || error > c.Input!.TolerancePercent * c.PeriodMs / 100 + 1e-7)
                    throw new InvalidDataException($"第 {i+1} 帧时基偏差超限，请检查丢帧、重复帧或记录周期");
                max = Math.Max(max, error);
                visit?.Invoke(i, time);
            }
        }
        catch (EndOfStreamException ex) { throw new InvalidDataException("原始时间戳不完整", ex); }
        if (input.ReadByte() >= 0 || max != MaxErrorMs) throw new InvalidDataException("原始时间戳长度或偏差不一致");
    }
}
