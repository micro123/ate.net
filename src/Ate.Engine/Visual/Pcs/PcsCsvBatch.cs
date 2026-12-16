using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Ate.Visual;

public static partial class PcsCsv
{
    private static string Axis(PcsCase c) => c.Ordinal ? "index" : "time_ms";
    private static string HeaderLine(PcsCase c, string[] names) => Axis(c) + "," + string.Join(",",names);

    public static int ExportTemplates(PcsPlan plan, int[] items, string file)
    {
        plan.Validate();
        var rows = plan.Cases.Where(c => items.Contains(c.Item) && c.Capture == null)
            .Select(c => (Case:c, Names:plan.RequiredChannels(c))).Where(x => x.Names.Length != 0).ToArray();
        if (rows.Length == 0) throw new InvalidDataException("没有空白的预设通道工况，请先补齐所选标准工况");
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen:true))
        {
            foreach (var (c, names) in rows)
            {
                using var csv = new StreamWriter(zip.CreateEntry(c.Id + ".csv").Open(), new UTF8Encoding(true));
                csv.WriteLine(HeaderLine(c,names));
            }
            using var info = zip.CreateEntry("manifest.json").Open();
            JsonSerializer.Serialize(info,new
            {
                Instructions = "每个工况填写一份 CSV。time_ms 为同一时钟的毫秒数，index 为从 0 起的序号。按 Channels 中的单位填写，十进制小数点用 . 。导入前核对工况、参数和方向，批量导入按文件名匹配。",
                plan.Category, plan.Mode, plan.RatedKW, plan.RatedV, plan.RatedA, plan.MinDcV, plan.MaxDcV,
                plan.MaxDcA, plan.MinimumKW, plan.AuxV, plan.Regulation, plan.IqCapacityPercent,
                Cases = rows.Select(row =>
                {
                    var c = row.Case;
                    return new
                    {
                        File = c.Id + ".csv", c.Item, Title = PcsCatalog.Item(c.Item).Title, c.Mode, c.DcV, c.Level,
                        Axis = Axis(c), c.Count, PeriodMs = c.Ordinal ? (double?)null : c.PeriodMs,
                        Channels = row.Names.ToDictionary(n => n,n => PcsCapture.Channels[n]),
                        c.TargetChannel, c.Initial, c.Events, c.Ride, c.Load, Fingerprint = c.Fingerprint(plan)
                    };
                })
            },new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        using var target = new FileStream(file,FileMode.CreateNew,FileAccess.Write);
        buffer.WriteTo(target);
        return rows.Length;
    }

    public static PcsPlan ImportBatch(PcsPlan plan, int[] items, string[] files,
        CancellationToken token = default, Action<string>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        plan.Validate();
        var rows = plan.Cases.ToArray();
        var used = new HashSet<int>();
        long count = rows.Where(c => c.Capture != null).Sum(c => (long)c.Capture!.Mapping.Length * c.Count);
        foreach (string file in files)
        {
            token.ThrowIfCancellationRequested();
            string id = Path.GetFileNameWithoutExtension(file);
            int index = Array.FindIndex(rows,c => c.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
            if (!string.Equals(Path.GetExtension(file),".csv",StringComparison.OrdinalIgnoreCase) ||
                index < 0 || !items.Contains(rows[index].Item))
                throw new InvalidDataException($"{Path.GetFileName(file)} 未匹配启用的工况，请用工况编号命名 CSV");
            var c = rows[index];
            if (!used.Add(index)) throw new InvalidDataException(c.Id + " 重复选择");
            if (c.Capture != null) throw new InvalidDataException(c.Id + " 已有记录，请取消选择该文件");
            progress?.Invoke(c.Id);
            try
            {
                var names = Columns(file).Where(n => n != Axis(c)).ToArray();
                var required = plan.RequiredChannels(c);
                if (names.Any(n => !PcsCapture.Channels.ContainsKey(n)) || required.Except(names).Any())
                    throw new InvalidDataException("请核对模板列名与必需通道，非标准列名可在采集记录中单独映射");
                count += (long)names.Length * c.Count;
                if (count > 48_000_000) throw new InvalidDataException("单个工程最多保留 4800 万个通道数值，请分批归档");
                var maps = names.Select(n => new PcsMapping(n,n,PcsCapture.Channels[n])).ToArray();
                var data = Import(plan,c,file,Axis(c),c.Ordinal ? "序号" : "ms","CSV 同步记录",maps,token);
                rows[index] = c with { Capture = data };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
            {
                throw new InvalidDataException(c.Id + "  " + ex.Message,ex);
            }
        }
        return plan with { Cases = rows };
    }
}
