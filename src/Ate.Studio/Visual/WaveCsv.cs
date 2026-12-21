using System.Globalization;
using System.Text;
using Ate.DeviceSdk;

namespace Ate;

internal static class WaveCsv
{
    internal static double[] Read(string path)
    {
        byte[] bytes;
        try { bytes = RunPackage.ReadSnapshot(path,256 * 1024,default); }
        catch (InvalidDataException e) { throw new InvalidDataException("波形 CSV 不能为空或超过 256 KiB。",e); }
        var utf8 = new UTF8Encoding(false,true);
        string text;
        try { text = utf8.GetString(bytes); }
        catch (DecoderFallbackException e)
        {
            int line = bytes.AsSpan(0,e.Index).Count((byte)'\n') + 1;
            throw new InvalidDataException($"CSV 第 {line} 行不是有效的 UTF-8。",e);
        }
        using var reader = new StringReader(text.StartsWith('\uFEFF') ? text[1..] : text);
        List<double> values = [];
        int row = 0;
        bool indexed = false;
        while (reader.ReadLine() is { } line)
        {
            row++;
            if (row == 1 && line.Trim() is "index,value" or "value")
            {
                indexed = line.Trim() == "index,value";
                continue;
            }
            if (values.Count == PeriodicWave.MaxSamples)
                throw new InvalidDataException($"CSV 第 {row} 行超过 {PeriodicWave.MaxSamples} 点上限。");
            if (indexed)
            {
                int comma = line.IndexOf(',');
                if (comma < 1 || !int.TryParse(line.AsSpan(0,comma).Trim(),NumberStyles.None,
                        CultureInfo.InvariantCulture,out int index) || index != values.Count)
                    throw new InvalidDataException($"CSV 第 {row} 行应为序号 {values.Count} 和数值。");
                line = line[(comma+1)..];
            }
            if (line.Contains(',') || line.Contains('\0') ||
                !double.TryParse(line,NumberStyles.Float,CultureInfo.InvariantCulture,out double value) ||
                !double.IsFinite(value) || value is < -1 or > 1)
                throw new InvalidDataException($"CSV 第 {row} 行需要一个 −1 至 1 的数值。两列数据请添加表头 index,value。");
            values.Add(value);
        }
        if (values.Count < 2) throw new InvalidDataException($"CSV 第 {row+1} 行缺少采样值，至少需要 2 点。");
        return [..values];
    }
}
