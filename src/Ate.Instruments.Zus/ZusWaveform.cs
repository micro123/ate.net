using System.Buffers.Binary;
using System.Text;
using SimpleSharp.SignalProcessing;

namespace Ate.Instruments.Zus;

/// <summary>One ZUS WFM record. The original file and the calibrated samples have the same lifetime.</summary>
public sealed class ZusWaveform
{
    internal const int MaximumBytes = 128 * 1024 * 1024;
    private const int HeaderBytes = 392;
    private readonly byte[] _file;
    public string Device { get; }
    public string Firmware { get; }
    public string Format { get; }
    public string Unit { get; }
    public double StartSeconds { get; }
    public double EndSeconds { get; }
    public double TriggerSeconds { get; }
    public double FirstSeconds => StartSeconds - TriggerSeconds;
    public double SampleRateHz { get; }
    public double ProbeFactor { get; }
    public double VoltsPerDivision { get; }
    public double Offset { get; }
    public double SecondsPerDivision { get; }
    public ReadOnlyMemory<double> Samples { get; }
    public SampleStatistics Statistics { get; }

    public static async Task<ZusWaveform> OpenAsync(string path, CancellationToken token = default)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        if (input.Length is < HeaderBytes or > MaximumBytes) throw new InvalidDataException("WFM 文件长度无效。");
        byte[] bytes = new byte[input.Length];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (input.ReadByte() != -1) throw new InvalidDataException("读取期间 WFM 文件发生变化。");
        return new(bytes, token);
    }

    // ZUS programming manual, chapter 24. WFM fields are little-endian, independent of host byte order.
    internal ZusWaveform(byte[] bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length is < HeaderBytes or > MaximumBytes || !bytes.AsSpan(0, 4).SequenceEqual("WFM\0"u8))
            throw new InvalidDataException("波形不是有效的 ZUS WFM 文件。");
        _file = bytes;
        string Text(int offset, int length)
        {
            var field = bytes.AsSpan(offset, length);
            int end = field.IndexOf((byte)0);
            string text = Encoding.UTF8.GetString(end < 0 ? field : field[..end]).Trim();
            if (text.Any(char.IsControl)) throw new InvalidDataException("WFM 文本字段无效。");
            return text;
        }
        double Field(int offset) => BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(offset));
        Device = Text(4, 64);
        Firmware = Text(68, 128);
        Format = Text(196, 40);
        Unit = Text(328, 64);
        int type = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(240));
        int width = type switch
        {
            0 or 1 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 7 => 8,
            _ => throw new InvalidDataException("WFM 采样类型不受支持。")
        };
        int count = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(312));
        if (count is < 1 or > 50_000_000 || HeaderBytes + count * width != bytes.Length)
            throw new InvalidDataException("WFM 点数与数据长度不符，或超过 5000 万点。");
        SecondsPerDivision = Field(248);
        VoltsPerDivision = Field(264);
        Offset = Field(272);
        StartSeconds = Field(280);
        EndSeconds = Field(288);
        SampleRateHz = Field(296);
        TriggerSeconds = Field(304);
        ProbeFactor = Field(320);
        if (!Positive(SecondsPerDivision) || !Positive(VoltsPerDivision) || !double.IsFinite(Offset) ||
            !double.IsFinite(EndSeconds) || EndSeconds < StartSeconds || !double.IsFinite(FirstSeconds) ||
            !Positive(SampleRateHz) || !double.IsFinite(FirstSeconds + count / SampleRateHz) ||
            !double.IsFinite(ProbeFactor) || string.IsNullOrEmpty(Unit))
            throw new InvalidDataException("WFM 的时基、单位或刻度无效。");

        var values = new double[count];
        var stats = new SampleStatisticsAccumulator(includeDeviation: false);
        var data = bytes.AsSpan(HeaderBytes);
        for (int i = 0; i < count; i++, data = data[width..])
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            double value = type switch
            {
                0 => data[0],
                1 => unchecked((sbyte)data[0]),
                2 => BinaryPrimitives.ReadUInt16LittleEndian(data),
                3 => BinaryPrimitives.ReadInt16LittleEndian(data),
                4 => BinaryPrimitives.ReadUInt32LittleEndian(data),
                5 => BinaryPrimitives.ReadInt32LittleEndian(data),
                6 => BinaryPrimitives.ReadSingleLittleEndian(data),
                _ => BinaryPrimitives.ReadDoubleLittleEndian(data)
            };
            // Floating samples are already in engineering units. Do not apply the probe factor twice.
            if (type < 6) value = (value - 2048) * (VoltsPerDivision / 400) - Offset;
            if (!double.IsFinite(value)) throw new InvalidDataException($"WFM 第 {i + 1} 点不是有限值。");
            values[i] = value;
            stats.Add(value);
        }
        Samples = values;
        Statistics = stats.Snapshot;
        if (Statistics.PeakToPeak is not double span || !double.IsFinite(span))
            throw new InvalidDataException("WFM 峰峰值超出数值范围。");
        static bool Positive(double n) => n > 0 && double.IsFinite(n);
    }

    public Task SaveAsync(string path, CancellationToken token = default) => WriteNew(path, false, token);
    public Task ExportCsvAsync(string path, CancellationToken token = default) => WriteNew(path, true, token);

    private async Task WriteNew(string path, bool csv, CancellationToken token)
    {
        if (csv && Unit != "V") throw new InvalidDataException("电压 CSV 仅支持单位为 V 的记录。");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                if (!csv) await stream.WriteAsync(_file, token).ConfigureAwait(false);
                else
                {
                    await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 65536, leaveOpen: true);
                    await writer.WriteLineAsync("time_s,voltage_V").ConfigureAwait(false);
                    for (int i = 0; i < Samples.Length; i++)
                    {
                        if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                        string row = FormattableString.Invariant($"{FirstSeconds + i / SampleRateHz:R},{Samples.Span[i]:R}");
                        await writer.WriteLineAsync(row).ConfigureAwait(false);
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: false);
        }
        finally { File.Delete(temp); }
    }
}
