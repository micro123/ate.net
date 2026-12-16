using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Visual;

public sealed record PcsEvent(double AtMs, double Target, double RampMs = 0);

public sealed record PcsCase(string Id, int Item, string Mode, double DcV, double Level, double DurationMs,
    double PeriodMs, PcsEvent[] Events)
{
    public PcsCapture? Capture { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PcsInput? Input { get; init; }
    public PcsRule[] Rules { get; init; } = [];
    public PcsRide? Ride { get; init; }
    public PcsLoad? Load { get; init; }
    public double Initial { get; init; }
    public string TargetChannel { get; init; } = "Pac";
    public bool Ordinal => Item is 20 or 36 or 57;
    public int Lines { get; init; }
    public string Description => Mode + (DcV == 0 ? "" : $"   {DcV:G6} V") + $"   {Level:G6}%";

    public int Count
    {
        get
        {
            if (Ordinal)
            {
                int countRows = Item == 36 ? 4 : Lines;
                if (countRows is < 1 or > 96 || PeriodMs != 1 || Events.Length != 0 || Rules.Length != 0)
                    throw new InvalidDataException("测点记录须有 1 至 96 行，按序号排列，不使用时序判据");
                return countRows;
            }
            double count = DurationMs / PeriodMs;
            if (count == 1 && Item is 21 or 23) return 1;
            if (!double.IsFinite(count) || count < 2 || count > 2_000_000 || Math.Abs(count - Math.Round(count)) > 1e-6)
                throw new InvalidDataException($"{Id} 时长须为记录周期的整数倍，允许 2 至 2000000 点");
            return (int)Math.Round(count);
        }
    }

    internal void Validate(PcsPlan plan)
    {
        PcsCatalog.Item(Item);
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 48 || !Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ||
            string.IsNullOrWhiteSpace(Mode) || Mode.Length > 32 || Mode.Any(char.IsControl) || !double.IsFinite(Initial) ||
            !double.IsFinite(Level) || !double.IsFinite(DcV) || DcV < 0 || DurationMs is <= 0 or > 86400000 ||
            PeriodMs < .001 || Events is not { Length: <= 256 } ||
            string.IsNullOrEmpty(TargetChannel) || !PcsCapture.Channels.ContainsKey(TargetChannel) || !Ordinal && Lines != 0)
            throw new InvalidDataException("工况编号、模式、设定值或采样参数无效");
        _ = Count;
        if (Rules is not { Length: <= 64 } || Rules.Any(r => r == null) ||
            Rules.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Rules.Length)
            throw new InvalidDataException("每组工况最多 64 条判据，名称不能重复");
        foreach (var rule in Rules) rule.Validate(this);
        if (Ride is { } fault && (Item is < 27 or > 29 || string.IsNullOrWhiteSpace(fault.Fault) ||
            fault.Fault.Length > 12 || fault.Repeat is < 0 or > 2 || !double.IsFinite(fault.Gain) || fault.Gain is < 0 or > 3))
            throw new InvalidDataException("故障类型、增益或轮次无效");
        if (Load is { } load && (Item != 33 || load.ActiveOffset is < -10 or > 10 || load.ReactiveOffset is < -99 or > 99))
            throw new InvalidDataException("请核对防孤岛工况的负载偏差");
        double previous = -1, end = 0;
        foreach (var e in Events)
        {
            if (e == null || !double.IsFinite(e.AtMs) || !double.IsFinite(e.RampMs) || !double.IsFinite(e.Target) ||
                e.AtMs <= previous || e.AtMs < end || e.RampMs < 0 || e.AtMs >= DurationMs || e.AtMs + e.RampMs > DurationMs)
                throw new InvalidDataException($"{Id} 事件需按时刻递增，斜坡不可重叠或超出窗口");
            previous = e.AtMs;
            end = previous + e.RampMs;
        }
        Input?.Validate(this);
        Capture?.Validate(plan, this);
    }

    internal string Fingerprint(PcsPlan plan) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Id, Item, Mode, DcV, Level, DurationMs, PeriodMs, Events, Initial, TargetChannel, Lines,
        Regulation = Item is 12 or 13 ? plan.Regulation : null,
        Ride, Load, Capacity = Ride != null ? plan.IqCapacityPercent : 0,
        plan.Category, GridMode = plan.Mode, plan.RatedKW, plan.RatedV, plan.RatedA,
        plan.MinDcV, plan.MaxDcV, plan.MaxDcA, plan.MinimumKW
    })));

    public double Setpoint(double time)
    {
        double value = Initial;
        foreach (var change in Events)
        {
            if (time < change.AtMs) break;
            if (time < change.AtMs + change.RampMs)
                return double.Lerp(value, change.Target, (time - change.AtMs) / change.RampMs);
            value = change.Target;
        }
        return value;
    }
}

public sealed record PcsMapping(string Source, string Channel, string Unit, double Scale = 1, double Offset = 0);

public sealed record PcsCapture(string Source, string Clock, double StartMs, string SourceHash,
    string ConditionHash, PcsMapping[] Mapping, byte[] Data, string Checksum)
{
    public string TimeColumn { get; init; } = "time_ms";
    public string TimeUnit { get; init; } = "ms";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PcsTimingLog? Timing { get; init; }
    public static readonly IReadOnlyDictionary<string, string> Channels = new Dictionary<string, string>
    {
        ["Pdc"]="kW", ["Pac"]="kW", ["Paux"]="kW", ["Qac"]="kvar", ["Vac"]="V", ["Vdc"]="V", ["Vload"]="V",
        ["Iac"]="A", ["Idc"]="A", ["Igrid"]="A", ["F"]="Hz", ["PF"]="1", ["Run"]="1", ["Alarm"]="1",
        ["Vripple"]="V", ["Iripple"]="A", ["Id"]="A", ["Iq"]="A", ["Ineg"]="A", ["Vneg"]="V",
        ["THD"]="%", ["Unbalance"]="%", ["Phase"]="deg", ["Pst"]="1", ["Plt"]="1", ["Noise"]="dB",
        ["Background"]="dB", ["Temp"]="°C", ["Sync"]="1", ["Iharm"]="A", ["Uaux"]="V", ["Trip"]="1",
        ["Grid"]="1", ["Order"]="1", ["Ioffset"]="A", ["Udev"]="%", ["InterV"]="V", ["FundV"]="V", ["Vpos"]="V",
        ["PL"]="kW", ["QL"]="kvar", ["QC"]="kvar", ["Auto"]="1",
        ["Fault"]="1", ["Riso"]="kΩ", ["Rlimit"]="kΩ", ["CmdRun"]="1", ["Pset"]="kW",
        ["Battery"]="1", ["BmsLink"]="1", ["MonitorLink"]="1", ["FaultCount"]="1",
        ["Echarge"]="kWh", ["Edischarge"]="kWh", ["StoredDays"]="d", ["EventCount"]="1"
    };

    internal const int MaxValues = 4_000_000;

    internal void Validate(PcsPlan plan, PcsCase condition)
    {
        if (Source is not ("仿真" or "文件回放" or "回环" or "设备记录") ||
            string.IsNullOrWhiteSpace(TimeColumn) || TimeColumn.Length > 96 || TimeColumn.Any(char.IsControl) ||
            (condition.Ordinal ? TimeUnit != "序号" : TimeUnit is not ("ms" or "µs" or "s")) || Mapping?.Any(m =>
                string.Equals(m?.Source, TimeColumn, StringComparison.OrdinalIgnoreCase)) == true ||
            string.IsNullOrWhiteSpace(Clock) || Clock.Length > 64 || Clock.Any(char.IsControl) ||
            !double.IsFinite(StartMs) || SourceHash is not { Length: 64 } || !SourceHash.All(char.IsAsciiHexDigit) ||
            Mapping is not { Length: >= 1 and <= 48 } || Mapping.Length * (long)condition.Count > MaxValues ||
            Data is not { Length: > 0 } || Checksum != Convert.ToHexString(SHA256.HashData(Data)))
            throw new InvalidDataException($"{condition.Id} 记录来源、时基或摘要无效");
        ValidateMapping(Mapping);
        if (Timing == null && Source is "回环" or "设备记录")
            throw new InvalidDataException("设备记录缺少原始时基");
        Timing?.Validate(condition, this);
        if (condition.Fingerprint(plan) != ConditionHash)
            throw new InvalidDataException($"{condition.Id} 参数已改变，请先移除原记录再修改");
    }

    internal static void ValidateMapping(PcsMapping[] maps)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>();
        foreach (var m in maps)
            if (m == null || string.IsNullOrWhiteSpace(m.Source) || m.Source.Length > 96 || m.Source.Any(char.IsControl) ||
                !used.Add(m.Source) || string.IsNullOrWhiteSpace(m.Channel) || !targets.Add(m.Channel) ||
                !Channels.TryGetValue(m.Channel, out var unit) || unit != m.Unit && ScalarMath.Factor(m.Unit, unit) == null ||
                !double.IsFinite(m.Scale) || m.Scale == 0 || !double.IsFinite(m.Offset))
                throw new InvalidDataException("通道、列名、换算比例或单位不匹配，列与通道均不能重复");
    }

    internal static PcsCapture Pack(PcsPlan plan, PcsCase condition, string source, string clock,
        double start, PcsMapping[] mapping, double[][] columns, string? originalHash = null,
        string timeColumn = "time_ms", string timeUnit = "ms", PcsTimingLog? timing = null)
    {
        if (columns.Length != mapping.Length || columns.Length * (long)condition.Count > MaxValues ||
            columns.Any(col => col.Length != condition.Count))
            throw new InvalidDataException("通道点数或记录规模不匹配");
        using var stream = new MemoryStream();
        using (var zip = new ZLibStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new BinaryWriter(zip))
            foreach (var column in columns)
                foreach (var value in column)
                {
                    if (!double.IsFinite(value)) throw new InvalidDataException("记录中含无效数值");
                    writer.Write(value);
                }
        var data = stream.ToArray();
        string digest = Convert.ToHexString(SHA256.HashData(data));
        var capture = new PcsCapture(source, clock, start, originalHash ?? digest, condition.Fingerprint(plan), mapping, data, digest)
            { TimeColumn = condition.Ordinal && timeColumn == "time_ms" ? "index" : timeColumn,
              TimeUnit = condition.Ordinal ? "序号" : timeUnit, Timing = timing };
        capture.Validate(plan, condition);
        return capture;
    }

    internal PcsSeries Unpack(PcsCase condition, CancellationToken token = default)
    {
        var columns = new Dictionary<string, double[]>();
        ReadSamples(condition, token, columns);
        return new(condition, columns);
    }

    // Project checks consume the same bytes as analysis without allocating each channel.
    internal void ReadSamples(PcsCase condition, CancellationToken token, Dictionary<string, double[]>? columns = null,
        Action<int, double>? visitTime = null)
    {
        Timing?.CheckSamples(condition, StartMs, token, visitTime);
        using var stream = new MemoryStream(Data, writable: false);
        using var zip = new ZLibStream(stream, CompressionMode.Decompress);
        int points = condition.Count;
        const int block = 1024;
        Span<byte> buffer = stackalloc byte[block * sizeof(double)];
        try
        {
            foreach (var m in Mapping)
            {
                double[]? samples = null;
                if (columns != null) columns[m.Channel] = samples = new double[points];
                for (int start = 0; start < points; start += block)
                {
                    token.ThrowIfCancellationRequested();
                    int size = Math.Min(block, points - start);
                    zip.ReadExactly(buffer[..(size * sizeof(double))]);
                    for (int i = 0; i < size; i++)
                    {
                        double value = BinaryPrimitives.ReadDoubleLittleEndian(buffer[(i * sizeof(double))..]);
                        if (!double.IsFinite(value)) throw new InvalidDataException("记录含无效数值");
                        if (samples != null) samples[start + i] = value;
                    }
                }
            }
            if (zip.ReadByte() >= 0) throw new InvalidDataException("记录超出预定样本数");
        }
        catch (EndOfStreamException ex) { throw new InvalidDataException("采集记录不完整", ex); }
    }
}

internal sealed partial class PcsSeries(PcsCase condition, IReadOnlyDictionary<string, double[]> columns)
{
    internal PcsCase Condition => condition;
    internal IReadOnlyDictionary<string, double[]> Columns => columns;

    internal double[] Channel(string name) => columns.TryGetValue(name, out var data) ? data
        : throw new InvalidDataException($"{condition.Id} 缺少 {name} 通道");

    internal int Index(double ms) => (int)Math.Ceiling(ms / condition.PeriodMs - 1e-9);

    internal ReadOnlySpan<double> Window(string name, double fromMs = 0, double? endMs = null)
    {
        double end = endMs ?? condition.DurationMs;
        if (!double.IsFinite(fromMs) || !double.IsFinite(end) || fromMs < 0 || end > condition.DurationMs ||
            Index(fromMs) >= Index(end)) throw new InvalidDataException($"{condition.Id} 统计区间无效");
        return Channel(name).AsSpan(Index(fromMs), Index(end) - Index(fromMs));
    }

    internal static double Mean(ReadOnlySpan<double> values)
    {
        double sum = 0, correction = 0;
        foreach (double value in values)
        {
            double y = value - correction, next = sum + y;
            correction = (next - sum) - y;
            sum = next;
        }
        if (values.IsEmpty || !double.IsFinite(sum)) throw new InvalidDataException("无法计算有效均值");
        return sum / values.Length;
    }
}
