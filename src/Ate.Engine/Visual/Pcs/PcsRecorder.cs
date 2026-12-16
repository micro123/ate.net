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

internal readonly record struct PcsFrame(double TimeMs, double[] Raw);
internal readonly record struct PcsProgress(bool Triggered, int Stored, int Count, double TimeMs, double? Monitor);

internal static class PcsRecorder
{
    internal static async Task<PcsCapture> Record(PcsPlan plan, PcsCase c, string source,
        IAsyncEnumerable<PcsFrame> frames, CancellationToken token, Action<PcsProgress>? progress = null)
    {
        var config = c.Input ?? throw new InvalidDataException("请先应用点表");
        if (c.Capture != null) throw new InvalidDataException("请先移除工况原记录");
        c.Validate(plan);
        token.ThrowIfCancellationRequested();
        var started = DateTimeOffset.UtcNow;
        int count = c.Count, before = config.Before, width = config.Points.Length;
        int monitor = Array.FindIndex(config.Points, p => p.Channel == config.TriggerChannel);
        var ring = new double[before * (width + 1)];
        int head = 0, filled = 0, written = 0;
        double first = 0, previous = double.NaN, maxError = 0;
        bool triggered = false;
        long nextProgress = 0;
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        using var spool = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
            FileOptions.DeleteOnClose | FileOptions.SequentialScan);
        using var output = new BinaryWriter(spool, System.Text.Encoding.UTF8, true);
        void Append(double time, ReadOnlySpan<double> raw)
        {
            if (written == 0) first = time;
            double error = Math.Abs((time - first) - written * c.PeriodMs);
            if (error > config.TolerancePercent * c.PeriodMs / 100 + 1e-7)
                throw new InvalidDataException($"第 {written+1} 帧时间错位 {error:G6} ms，请核对时基");
            maxError = Math.Max(maxError, error);
            output.Write(time);
            foreach (var v in raw) output.Write(v);
            written++;
        }
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        wait.CancelAfter(TimeSpan.FromMilliseconds(config.TimeoutMs + before * c.PeriodMs));
        try
        {
            await foreach (var frame in frames.WithCancellation(wait.Token).ConfigureAwait(false))
            {
                wait.Token.ThrowIfCancellationRequested();
                if (!double.IsFinite(frame.TimeMs) || frame.Raw.Length != width || frame.Raw.Any(v => !double.IsFinite(v)))
                    throw new InvalidDataException("采集帧含无效时间、通道或数值");
                double current = monitor < 0 ? 0 :
                    frame.Raw[monitor] * config.Points[monitor].Scale + config.Points[monitor].Offset;
                if (!double.IsFinite(current)) throw new InvalidDataException("触发通道数值溢出");
                if (!triggered && filled == before && config.Fire(previous, current))
                {
                    triggered = true;
                    wait.CancelAfter(TimeSpan.FromMilliseconds((count - before) * c.PeriodMs + config.ReplyMs));
                    for (int i = 0; i < before; i++)
                    {
                        if (i % 4096 == 0) wait.Token.ThrowIfCancellationRequested();
                        int k = ((head + i) % before) * (width + 1);
                        Append(ring[k], ring.AsSpan(k + 1, width));
                    }
                    nextProgress = 0;
                }
                previous = current;
                if (triggered) Append(frame.TimeMs, frame.Raw);
                else if (before > 0)
                {
                    int k = head * (width + 1);
                    ring[k] = frame.TimeMs;
                    frame.Raw.CopyTo(ring, k + 1);
                    head = (head + 1) % before;
                    filled = Math.Min(filled + 1, before);
                }
                if (progress != null && (written == count || Environment.TickCount64 >= nextProgress))
                {
                    progress(new(triggered, triggered ? written : filled, count, frame.TimeMs, monitor < 0 ? null : current));
                    nextProgress = Environment.TickCount64 + 150;
                }
                if (written == count) break;
            }
            wait.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new TimeoutException(triggered ? "采集超时，记录未保存" : "等待触发超时，记录未保存");
        }
        if (written != count)
            throw new InvalidDataException(triggered ? $"记录中断，收到 {written} / {count} 帧" : "数据源结束前未满足触发条件");
        output.Flush();
        spool.Position = 0;
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(spool, token));
        spool.Position = 0;
        using var reader = new BinaryReader(spool, System.Text.Encoding.UTF8, true);
        var columns = config.Points.Select(_ => new double[count]).ToArray();
        using var times = new MemoryStream();
        using (var zip = new ZLibStream(times, CompressionLevel.Fastest, true))
        using (var writer = new BinaryWriter(zip))
            for (int i = 0; i < count; i++)
            {
                if (i % 4096 == 0) token.ThrowIfCancellationRequested();
                writer.Write(reader.ReadDouble());
                for (int j = 0; j < width; j++)
                    columns[j][i] = reader.ReadDouble() * config.Points[j].Scale + config.Points[j].Offset;
            }
        byte[] stamps = times.ToArray();
        var log = new PcsTimingLog(config.Digest(), started, stamps, Convert.ToHexString(SHA256.HashData(stamps)), maxError);
        return PcsCapture.Pack(plan, c, source, config.TimeBase, first, config.Maps(), columns, hash, timing: log);
    }
}
