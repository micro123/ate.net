using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Visual;

[JsonConverter(typeof(JsonStringEnumConverter<PcsProtocol>))]
public enum PcsProtocol { TimedTcp, ModbusTcp, ModbusRtu, SocketCan }

[JsonConverter(typeof(JsonStringEnumConverter<PcsTrigger>))]
public enum PcsTrigger { Immediate, Rising, Falling, AtLeast, AtMost, Equal }

public sealed record PcsPoint(string Channel, int Address, string Format = "U16", string Order = "ABCD",
    double Scale = 1, double Offset = 0, uint CanId = 0, bool Extended = false, int Bit = 0)
{
    public static readonly string[] Formats = ["U16", "I16", "U32", "I32", "F32", "Bit"];
    public static readonly string[] Orders = ["ABCD", "CDAB", "BADC", "DCBA"];
    internal int Size => Format is "F32" or "I32" or "U32" ? 4 : 2;
    internal uint Frame => CanId | (Extended ? 0x80000000u : 0);

    internal PcsMapping Mapping(PcsProtocol kind)
    {
        string source = (kind switch
        {
            PcsProtocol.TimedTcp => $"列 {Address + 1}",
            PcsProtocol.SocketCan => $"{CanId.ToString(Extended ? "X8" : "X3")}@{Address}",
            _ => $"R{Address}"
        }) + (Format == "Bit" && kind != PcsProtocol.TimedTcp ? $".{Bit}" : "");
        return new(source, Channel, PcsCapture.Channels[Channel], Scale, Offset);
    }

    internal void Validate(PcsProtocol protocol)
    {
        if (Channel == null || !PcsCapture.Channels.ContainsKey(Channel) || Address < 0 ||
            !double.IsFinite(Scale) || Scale == 0 || !double.IsFinite(Offset) ||
            !Formats.Contains(Format) || !Orders.Contains(Order) || Bit is < 0 or > 15)
            throw new InvalidDataException("请检查通道、地址、数值格式或换算参数");
        if (protocol switch
        {
            PcsProtocol.TimedTcp => Address >= 128,
            PcsProtocol.SocketCan => CanId > (Extended ? 0x1FFFFFFFu : 0x7FFu) || Address > 8 - Size,
            _ => Address > 65536 - Size / 2
        }) throw new InvalidDataException($"{Channel} 地址超出报文或寄存器范围");
    }

    internal double Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < Size) throw new InvalidDataException($"{Channel} 报文不完整");
        Span<byte> bytes = stackalloc byte[4];
        int swap = (Order is "DCBA" or "BADC" ? 1 : 0) | (Size == 4 && Order is "CDAB" or "DCBA" ? 2 : 0);
        for (int i = 0; i < Size; i++) bytes[i] = data[i ^ swap];
        return Format switch
        {
            "U16" => BinaryPrimitives.ReadUInt16BigEndian(bytes),
            "I16" => BinaryPrimitives.ReadInt16BigEndian(bytes),
            "U32" => BinaryPrimitives.ReadUInt32BigEndian(bytes),
            "I32" => BinaryPrimitives.ReadInt32BigEndian(bytes),
            "F32" => BinaryPrimitives.ReadSingleBigEndian(bytes),
            "Bit" => (BinaryPrimitives.ReadUInt16BigEndian(bytes) >> Bit) & 1,
            _ => throw new InvalidDataException("点表格式无效")
        };
    }
}

// A recipe describes the data seen at the connector. Physical endpoint names stay out of projects.
public sealed record PcsInput(PcsProtocol Protocol, PcsPoint[] Points)
{
    private static readonly JsonSerializerOptions PointFile = new(VisualProject.Json) { WriteIndented = true };

    public static PcsInput Read(string path, PcsCase c)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 128000) throw new InvalidDataException("点表超过 128 KB");
        var input = JsonSerializer.Deserialize<PcsInput>(file, PointFile) ?? throw new InvalidDataException("空点表");
        input.Validate(c);
        return input;
    }

    public void Export(string path, PcsCase c)
    {
        Validate(c);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(file, this, PointFile);
    }

    public string Clock { get; init; } = "采集装置";
    public int UnitId { get; init; } = 1;
    public int Function { get; init; } = 4;
    public int Baud { get; init; } = 19200;
    public string SerialMode { get; init; } = "8E1";
    public double TolerancePercent { get; init; } = 0.001;
    public PcsTrigger Trigger { get; init; }
    public string TriggerChannel { get; init; } = "";
    public double Threshold { get; init; }
    public int Before { get; init; }
    public int TimeoutMs { get; init; } = 30000;
    public int ReplyMs { get; init; } = 3000;
    public bool Poll => Protocol is PcsProtocol.ModbusTcp or PcsProtocol.ModbusRtu;
    public string TimeBase => Protocol switch
    {
        PcsProtocol.TimedTcp => Clock, PcsProtocol.SocketCan => "CAN 接收时间", _ => "主机轮询完成时间"
    };
    internal string Digest() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, VisualProject.Json)));
    internal PcsMapping[] Maps() => Points.Select(p => p.Mapping(Protocol)).ToArray();

    internal void Validate(PcsCase c)
    {
        if (c.Ordinal) throw new InvalidDataException("测点序号记录请用文件导入");
        if (!Enum.IsDefined(Protocol) || !Enum.IsDefined(Trigger) || string.IsNullOrWhiteSpace(Clock) ||
            !PcsSession.Valid(Clock,64) || TriggerChannel == null || Points is not { Length: >= 1 and <= 48 } ||
            Points.Any(p => p == null) || (long)Points.Length * c.Count > PcsCapture.MaxValues)
            throw new InvalidDataException("点表、时钟、触发条件或记录规模无效");
        foreach (var point in Points) point.Validate(Protocol);
        PcsCapture.ValidateMapping(Maps());
        if (!double.IsFinite(Threshold) || Before < 0 || Before >= c.Count ||
            (Trigger == PcsTrigger.Immediate ? Before != 0 : Points.All(p => p.Channel != TriggerChannel)) ||
            TimeoutMs is < 1 or > 86400000 || ReplyMs is < 1 or > 600000 ||
            !double.IsFinite(TolerancePercent) || TolerancePercent is < 0 or > 25)
            throw new InvalidDataException("请检查触发通道、预触发点数、超时或时基容差（0–25%）");
        if (Poll && (Function is not (3 or 4) || UnitId is < 1 or > 255 ||
            Protocol == PcsProtocol.ModbusRtu && UnitId > 247 ||
            Points.Max(p => p.Address + p.Size / 2) - Points.Min(p => p.Address) > 125 ||
            Baud is < 300 or > 4000000 || SerialMode is not ("8N1" or "8E1" or "8O1" or "8N2")))
            throw new InvalidDataException("只允许功能码 03 / 04、有效站号和连续块内最多 125 个寄存器，请检查串口格式");
    }

    internal bool Fire(double previous, double now) => Trigger switch
    {
        PcsTrigger.Immediate => true,
        PcsTrigger.Rising => previous < Threshold && now >= Threshold,
        PcsTrigger.Falling => previous > Threshold && now <= Threshold,
        PcsTrigger.AtLeast => now >= Threshold, PcsTrigger.AtMost => now <= Threshold,
        PcsTrigger.Equal => now == Threshold, _ => false
    };
}
