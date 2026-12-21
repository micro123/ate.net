using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Ate.DeviceSdk;

/// <summary>Logical slot zero selects the sine generator. Slots 1..N use consecutive device codes.</summary>
public sealed record WaveSlotMap(string Register, int SineCode, int FirstCode)
{
    public void Validate(int maximum)
    {
        if (string.IsNullOrWhiteSpace(Register) || maximum is < 1 or > PeriodicWave.MaxSlot ||
            SineCode is < 0 or > 9999 || FirstCode < 0 || FirstCode > 10000 - maximum ||
            SineCode >= FirstCode && SineCode < FirstCode + maximum)
            throw new InvalidDataException("波形槽编码无效，正弦码和任意波码必须独立且在 0 至 9999 之间。");
    }

    public int Encode(int slot, int maximum)
    {
        Validate(maximum);
        if (slot < 0 || slot > maximum) throw new InvalidDataException("逻辑槽号越界。");
        return slot == 0 ? SineCode : FirstCode + slot - 1;
    }

    public int Decode(int code, int maximum)
    {
        Validate(maximum);
        if (code == SineCode) return 0;
        if (code < FirstCode || code >= FirstCode + maximum) throw new InvalidDataException("设备返回未声明的波形码。");
        return code - FirstCode + 1;
    }
}

/// <summary>One period. Sample i is at phase i/N. The endpoint at phase 1 is implicit.</summary>
public sealed class PeriodicWave
{
    public const int MaxSlot = 64;
    public const int MaxSamples = 8192;
    public const int MaxProjectSamples = 65536;
    public const string Sine = "sine";
    [JsonInclude] public int Slot { get; private init; }
    [JsonInclude] public string Name { get; private init; }
    [JsonInclude] public ImmutableArray<double> Samples { get; private init; }
    [JsonIgnore] public string Digest { get; }
    [JsonIgnore] public double Mean { get; }

    [JsonConstructor]
    public PeriodicWave(int slot, string name, ImmutableArray<double> samples)
    {
        if (slot is < 1 or > MaxSlot || string.IsNullOrWhiteSpace(name) || name.Length > 48 ||
            name != name.Trim() || name.Any(char.IsControl))
            throw new InvalidDataException("波形槽号应为 1 至 64，名称限 1 至 48 个可见字符。");
        if (samples.IsDefault || samples.Length is < 2 or > MaxSamples)
            throw new InvalidDataException($"一周期需要 2 至 {MaxSamples} 点。");
        var raw = new byte[sizeof(double) * samples.Length];
        double sum = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double x = samples[i];
            if (!double.IsFinite(x) || x is < -1 or > 1)
                throw new InvalidDataException($"样本 {i} 须在 -1 至 1 之间。");
            BinaryPrimitives.WriteDoubleLittleEndian(raw.AsSpan(i * sizeof(double)), x == 0 ? 0d : x);
            sum += x;
        }
        Slot = slot;
        Name = name;
        Samples = samples;
        Mean = sum / samples.Length;
        Digest = Convert.ToHexString(SHA256.HashData(raw));
    }

    public double Sample(double cycles)
    {
        if (!double.IsFinite(cycles)) throw new ArgumentOutOfRangeException(nameof(cycles));
        double u = (cycles - Math.Floor(cycles)) * Samples.Length;
        int left = (int)u;
        if (left == Samples.Length) return Samples[0];
        double a = Samples[left], b = Samples[(left + 1) % Samples.Length];
        return a + (b - a) * (u - left);
    }
}
