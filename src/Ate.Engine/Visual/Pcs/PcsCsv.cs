using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace Ate.Visual;

public static partial class PcsCsv
{
    private static TextFieldParser Parser(Stream stream)
    {
        var parser = new TextFieldParser(stream, new UTF8Encoding(false, true), true, leaveOpen: true)
            { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = true };
        parser.SetDelimiters(",");
        return parser;
    }

    private static string[] Fields(TextFieldParser csv)
    {
        try { return csv.ReadFields() ?? throw new InvalidDataException("CSV 缺少记录"); }
        catch (MalformedLineException ex) { throw new InvalidDataException($"CSV 第 {ex.LineNumber} 行格式无效", ex); }
    }

    private static string[] Header(TextFieldParser csv)
    {
        var header = Fields(csv);
        if (header.Length is < 2 or > 128 || header.Any(h => string.IsNullOrWhiteSpace(h) || h.Length > 96 || h.Any(char.IsControl)) ||
            header.Distinct(StringComparer.OrdinalIgnoreCase).Count() != header.Length)
            throw new InvalidDataException("CSV 需要时间列与至少一个通道，表头不能空缺或重名");
        return header;
    }

    public static string[] Columns(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > 256_000_000) throw new InvalidDataException("CSV 超过 256 MB，请按工况拆分");
        using var csv = Parser(stream);
        return Header(csv);
    }

    public static PcsCapture Import(PcsPlan plan, PcsCase condition, string file, string timeColumn,
        string timeUnit, string clock, PcsMapping[] mapping, CancellationToken token = default)
    {
        condition.Validate(plan);
        PcsCapture.ValidateMapping(mapping);
        if (mapping.Length is < 1 or > 48 || mapping.Length * (long)condition.Count > PcsCapture.MaxValues)
            throw new InvalidDataException("请选择通道，单次记录最多 400 万个数值");
        double timeScale = condition.Ordinal ? 1 : ScalarMath.Factor(timeUnit, "ms")
            ?? throw new InvalidDataException("时间单位应为毫秒、微秒或秒");
        using var stream = File.OpenRead(file);
        if (stream.Length > 256_000_000) throw new InvalidDataException("CSV 超过 256 MB，请按工况拆分");
        string hash = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        using var csv = Parser(stream);
        var header = Header(csv);
        int Index(string name) => Array.FindIndex(header, h => string.Equals(h, name, StringComparison.OrdinalIgnoreCase));
        int time = Index(timeColumn);
        var indices = mapping.Select(m => Index(m.Source)).ToArray();
        if (time < 0 || indices.Any(i => i < 0 || i == time)) throw new InvalidDataException("时间列、数据列缺失或冲突");
        var factors = mapping.Select(m => (ScalarMath.Factor(m.Unit, PcsCapture.Channels[m.Channel]) ?? 1) * m.Scale).ToArray();
        var columns = mapping.Select(_ => new double[condition.Count]).ToArray();
        double start = 0;
        for (int i = 0; i < condition.Count; i++)
        {
            if (i % 256 == 0) token.ThrowIfCancellationRequested();
            if (csv.EndOfData) throw new InvalidDataException($"记录不足，需要 {condition.Count} 行，实际 {i} 行");
            string[] row = Fields(csv);
            if (row.Length != header.Length) throw new InvalidDataException($"第 {i+2} 行列数错误");
            double Number(int index)
            {
                if (!double.TryParse(row[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
                    throw new InvalidDataException($"第 {i+2} 行 {header[index]} 数据无效");
                return v;
            }
            double ms = Number(time) * timeScale;
            if (i == 0)
            {
                if (condition.Ordinal && ms != 0) throw new InvalidDataException("测点序号须从 0 开始");
                start = ms;
            }
            if (!double.IsFinite(ms) || Math.Abs((ms - start) - i * condition.PeriodMs) > Math.Max(1e-6, condition.PeriodMs * 1e-6))
                throw new InvalidDataException($"第 {i+2} 行时间错位，检查采样周期、丢点或重复点");
            for (int j = 0; j < mapping.Length; j++)
                columns[j][i] = Number(indices[j]) * factors[j] + mapping[j].Offset;
        }
        if (!csv.EndOfData) throw new InvalidDataException("记录超过工况窗口，请先裁剪多余数据");
        return PcsCapture.Pack(plan, condition, "文件回放", clock, start, mapping, columns, hash, timeColumn, timeUnit);
    }

    public static void ExportTimes(string file, PcsCase c)
    {
        var timing = c.Capture?.Timing ?? throw new InvalidDataException("当前记录无原始接收时间");
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        using var csv = new StreamWriter(stream, new UTF8Encoding(true));
        csv.WriteLine("index,time_ms,elapsed_ms,error_ms");
        timing.CheckSamples(c, c.Capture.StartMs, default, (i, time) =>
        {
            double elapsed = time - c.Capture.StartMs;
            csv.WriteLine(FormattableString.Invariant($"{i},{time:R},{elapsed:R},{elapsed-i*c.PeriodMs:R}"));
        });
    }

    public static void Export(string file, PcsCase condition, bool template = false, PcsPlan? plan = null)
    {
        var series = template ? null : condition.Capture?.Unpack(condition) ?? throw new InvalidDataException("请先取得采集记录");
        var names = series?.Columns.Keys.ToArray() ?? plan?.RequiredChannels(condition) ?? PcsPlan.Channels(condition.Item);
        if (names.Length == 0) throw new InvalidDataException("此项目请按实际通道编写表头");
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        using var csv = new StreamWriter(stream, new UTF8Encoding(true));
        csv.WriteLine(HeaderLine(condition, names));
        if (series == null) return;
        for (int i = 0; i < condition.Count; i++)
        {
            csv.Write((i * condition.PeriodMs).ToString("R", CultureInfo.InvariantCulture));
            foreach (string name in names) csv.Write("," + series.Channel(name)[i].ToString("R", CultureInfo.InvariantCulture));
            csv.WriteLine();
        }
    }
}
