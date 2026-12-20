using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ate.Scripts;

// The same binding checks run before code generation, on package admission and per station.
// A route unit describes a reading. A sweep argument is always a load current in amperes.
internal sealed record ManagedContract(Route Supply, Route Load, Route Meter, LibraryItem[] Items)
{
    internal const string Version = "DC/1";
    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static string Hash(string text) => Hash(Encoding.UTF8.GetBytes(text));
    internal string Digest() => Hash(JsonSerializer.SerializeToUtf8Bytes(new { Version, Supply, Load, Meter, Items }));

    internal static string Member(string id)
    {
        string name = id.Replace('-', '_');
        name = char.ToUpperInvariant(name[0]) + name[1..];
        return char.IsDigit(name[0]) ? "_" + name : name;
    }

    internal static ManagedContract Bind(LabPlan lab)
    {
        if (lab.SdkVersion != null || lab.Network != null)
            throw new InvalidDataException("lab.json  C# 仿真台架使用 DC/1，不支持 JS SDK 或外部信号网络。");
        if (lab.Nominal > 30 || lab.Routes.Length != 3)
            throw new InvalidDataException("lab.json  DC/1 要求 0–30 V 电源、电子负载和万用表各一台。");
        var names = new HashSet<string>(StringComparer.Ordinal)
        {
            "Station", "Serial", "Nominal", "SetLoadAsync", "SetVoltageAsync", "MeasureCurrentAsync",
            "MeasureVoltageAsync", "CheckPointAsync", "GetType", "ToString", "Equals", "GetHashCode", "IBench"
        };
        void Reserve(string member)
        {
            if (!names.Add(member)) throw new InvalidDataException("lab.json  生成的 C# 成员重名 " + member);
        }
        Route Device(string driver, string unit)
        {
            var list = lab.Routes.Where(r => r.Driver == driver).ToArray();
            if (list.Length != 1 || list[0].Unit != unit)
                throw new InvalidDataException($"lab.json  需要一个 {driver} 驱动，原始单位为 {unit}。");
            Reserve(Member(list[0].Role));
            return list[0];
        }
        var supply = Device("supply", "V");
        var load = Device("load", "A");
        var meter = Device("meter", "V");
        foreach (var item in lab.Library)
        {
            if (item.Role != meter.Role || item.Command != "read" || item.Method != "voltage" ||
                item.Unit != "V" || item.Min < 0 || item.Max > 5)
                throw new InvalidDataException($"lab.json  {item.Name} 必须绑定 {meter.Role}.read，使用 voltage 测量、电压限值 V 和 0–5 A 负载参数。");
            Reserve("Check" + Member(item.Name) + "Async");
        }
        if (!lab.Sequence.Any(s => s.Enabled))
            throw new InvalidDataException("lab.json  C# 工程至少需要一个启用的扫描步骤。");
        return new(supply, load, meter, lab.Library);
    }
}
