using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ate.Devices;
using Ate.Instruments;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

// This is data, not a provider selected by name from an assembly. The only transport is virtual UART.
internal sealed record LineRegister(string Name, string Unit, double Minimum, double Maximum,
    double Initial, int Decimals = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ReadDigits = 0)
{
    internal string FormatReply(double value)
    {
        string text = Format(value);
        int sign = text.StartsWith('-') ? 1 : 0;
        int digits = text.Length - sign - (Decimals > 0 ? Decimals + 1 : 0);
        return ReadDigits <= digits ? text : text.Insert(sign, new string('0', ReadDigits - digits));
    }

    internal string Format(double value)
    {
        if (!double.IsFinite(value) || value < Minimum || value > Maximum)
            throw new InvalidDataException($"{Name} 超出 {Minimum} 至 {Maximum} {Unit}。");
        var text = (value == 0 ? 0d : value).ToString("F" + Decimals, CultureInfo.InvariantCulture);
        if (double.Parse(text, CultureInfo.InvariantCulture) != value)
            throw new InvalidDataException($"{Name} 最多支持 {Decimals} 位小数。");
        return text;
    }
}

internal sealed record LineAction(string Name, string Title, string Kind, string Command, string? Register = null);
internal sealed record SineModel(string Frequency, string PeakToPeak);

internal sealed record LineDefinition(string Id, int Version, string Title, LineRegister[] Registers,
    LineAction[] Actions, SineModel? Sine = null, string OffCode = "0", string OnCode = "1")
{
    internal const int MaxBytes = 32768;
    private static readonly JsonSerializerOptions Json = new(RunPackage.Strict)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly ConditionalWeakTable<string, LineDefinition> Parsed = new();
    private static readonly ConditionalWeakTable<LineDefinition, DeviceDomain> Contracts = new();
    internal TestContractId Identity => new("custom." + Id, Version);
    internal DeviceDomain Domain => Contracts.GetValue(this, d => d.CreateDomain());
    internal LineAction? Find(string kind) => Actions.SingleOrDefault(a => a.Kind == kind);
    internal LineRegister Register(string name) => Registers.Single(r => r.Name == name);
    internal LineAction Method(string name) => Actions.Single(a => a.Name == name);
    internal string Encode() => JsonSerializer.Serialize(this, Json);

    internal static LineDefinition Import(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) throw new InvalidDataException("设备定义须在 32 KiB 以内。");
        try
        {
            var definition = JsonSerializer.Deserialize<LineDefinition>(bytes, Json) ??
                throw new InvalidDataException("设备定义为空。");
            definition.Validate();
            return definition;
        }
        catch (JsonException e) { throw new InvalidDataException($"设备定义字段无效 {e.Path}，请核对字段及类型。", e); }
    }

    internal static LineDefinition Parse(string text) => Parsed.GetValue(text, value =>
    {
        if (value.Length > MaxBytes) throw new InvalidDataException("设备定义过大。");
        var parsed = Import(Encoding.UTF8.GetBytes(value));
        if (parsed.Encode() != value) throw new InvalidDataException("驱动内的设备定义与规范格式不符。");
        return parsed;
    });

    private static bool Identifier(string name) => name is { Length: >= 1 and <= 32 } &&
        char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') &&
        name is not ("constructor" or "prototype" or "verifySafeState" or "then" or "toJSON" or "toString" or "valueOf");
    private static bool Label(string value) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 48 && !value.Any(char.IsControl) && value == value.Trim();
    private static bool Code(string value) => value is { Length: >= 1 and <= 8 } && value.All(char.IsAsciiDigit);

    internal void Validate()
    {
        if (!PluginManifest.ValidId(Id) || Id.Length > 23 || Version <= 0 || !Label(Title))
            throw new InvalidDataException("类型标识限 23 个小写字母、数字和横线，以字母开头。版本为正整数，名称限 48 字。");
        if (Registers is not { Length: <= 32 } || Actions is not { Length: > 0 and <= 32 } ||
            !Code(OnCode) || !Code(OffCode) || OnCode == OffCode)
            throw new InvalidDataException("需要 1 至 32 个动作，最多 32 个数值字段，开启与关闭状态码须为不同的数字串。");
        var registers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Registers)
        {
            if (r == null || !Identifier(r.Name) || !registers.Add(r.Name) ||
                r.Unit is not ("V" or "A" or "s" or "ms" or "us" or "Hz" or "kHz" or "W" or "Ohm" or "%" or "dB" or "degC" or "m" or "count") ||
                r.Decimals is < 0 or > 6 || r.ReadDigits is < 0 or > 9 ||
                !(r.Minimum >= -1e8 && r.Maximum <= 1e8 && r.Minimum <= r.Maximum))
                throw new InvalidDataException($"数值字段 {r?.Name} 的名称、单位、范围或精度无效。");
            r.Format(r.Minimum);
            r.Format(r.Maximum);
            r.Format(r.Initial);
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var labels = new HashSet<string>(StringComparer.Ordinal);
        var commands = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in Actions)
        {
            if (a == null || !Identifier(a.Name) || a.Name == "selftest" || !names.Add(a.Name) || !Label(a.Title) || !labels.Add(a.Title) ||
                a.Kind is not ("write" or "fixed" or "read" or "on" or "off" or "status"))
                throw new InvalidDataException($"动作 {a?.Name} 无效或重名。");
            if (a.Command is not { Length: > 0 and <= 32 } || a.Command.Trim() != a.Command ||
                a.Command.Any(c => c is < ' ' or > '~') || !commands.Add(a.Command))
                throw new InvalidDataException($"{a.Name} 的命令重复或不符合 ASCII 行格式。");
            if (a.Kind is "write" or "read" ? !Registers.Any(r => r.Name == a.Register) : a.Register != null)
                throw new InvalidDataException($"{a.Name} 的数值字段引用无效。");
        }
        foreach (var prefix in Actions.Where(a => a.Kind == "write"))
            if (Actions.Any(a => a != prefix && a.Command.StartsWith(prefix.Command, StringComparison.Ordinal)))
                throw new InvalidDataException($"写命令 {prefix.Name} 与其他命令重叠。");
        if (Actions.Any(a => a.Kind is "on" or "off" or "status") &&
            new[] { "on", "off", "status" }.Any(k => Actions.Count(a => a.Kind == k) != 1))
            throw new InvalidDataException("输出设备须分别提供唯一的开启、关闭和状态回读。");
        if (!Actions.Any(a => a.Kind is "read" or "status") || Registers.Any(r => !Actions.Any(a => a.Register == r.Name)))
            throw new InvalidDataException("至少需要一个读数或状态。每个数值字段都须被动作使用。");
        bool Writable(string name, string unit) => Registers.Any(r => r.Name == name && r.Unit == unit && r.Minimum >= 0)
            && Actions.Any(a => a.Kind == "write" && a.Register == name);
        if (Sine != null && (Find("on") == null || !Writable(Sine.Frequency, "Hz") || !Writable(Sine.PeakToPeak, "V")))
            throw new InvalidDataException("正弦激励需要可写的非负频率 Hz、峰峰值 V 和输出开关。");
        if (Encoding.UTF8.GetByteCount(Encode()) > MaxBytes)
            throw new InvalidDataException("规范化的设备定义超过 32 KiB。");
    }

    private DeviceDomain CreateDomain()
    {
        Validate();
        DevicePrimitive Primitive(LineAction action)
        {
            var register = action.Register == null ? null : Register(action.Register);
            var field = register == null ? null : new TestParameter(register.Name, TestValueKind.Number,
                Unit: register.Unit, Minimum: register.Minimum, Maximum: register.Maximum);
            bool write = action.Kind == "write";
            var output = action.Kind switch
            {
                "status" => new TestParameter("enabled", TestValueKind.Boolean),
                "read" => field,
                _ => null
            };
            var method = new TestDeviceMethod(action.Name, write ? [field!] : [], output == null ? [] : [output]);
            return new(action.Title, method, output?.Name ?? "", write ? register!.Initial : 0,
                write ? register!.Minimum : null, write ? register!.Maximum : null,
                Protect: Find("on") != null && action.Kind is "write" or "fixed" or "on",
                SafeCleanup: action.Kind == "off")
                { DecimalPlaces = write ? register!.Decimals : null };
        }
        var primitives = Actions.Select(Primitive).ToArray();
        var contract = new TestDeviceInterface(Identity, primitives.Select(p => p.Method).ToArray());
        async Task Cleanup(string role, TestStepContext context, CancellationToken token)
        {
            await context.DeviceAsync(role, Find("off")!.Name, cancellationToken: token);
            var status = await context.DeviceAsync(role, Find("status")!.Name, cancellationToken: token);
            if (status["enabled"].Boolean)
                throw new TestStepException("OutputEnabled", "未确认输出关闭。", stateKnown: false);
        }
        var signature = new
        {
            Id, Version, Title, Sine,
            Registers = Registers.OrderBy(r => r.Name, StringComparer.Ordinal)
                .Select(r => new { r.Name, r.Unit, r.Minimum, r.Maximum, r.Decimals }),
            Actions = Actions.OrderBy(a => a.Name, StringComparer.Ordinal)
                .Select(a => new { a.Name, a.Title, a.Kind, a.Register })
        };
        return new(Title, new InstrumentExtension(contract), contract, new("transport", CommunicationServices.Bytes),
            ["JavaScript"], ["uart"], ["none", "late", "malformed", "stuckon"], primitives, Find("off") != null ? Cleanup : null)
        {
            Definition = Encode(), ContractDigest = PluginPackage.Hash(signature), ReaderVersion = 5,
            TemplateName = Id, ServiceHelp = "transport.exchange(command)    虚拟 UART · ASCII + LF · 每个动作一次"
        };
    }

    internal string Generate()
    {
        Validate();
        var code = new StringBuilder("module.exports = {\n");
        foreach (var a in Actions)
        {
            string command = JsonSerializer.Serialize(a.Command);
            bool write = a.Kind == "write";
            if (write) command += $" + input.{a.Register}.toFixed({Register(a.Register!).Decimals})";
            code.Append("    ").Append(a.Name).Append(write ? "(input)" : "()").Append(" {\n")
                .Append("        const reply = transport.exchange(").Append(command).Append(");\n");
            string result = a.Kind switch
            {
                "status" => $"enabled: reply === {JsonSerializer.Serialize(OnCode)}",
                "read" => $"{a.Register}: Number(reply)",
                _ => ""
            };
            code.Append("        return {").Append(result).Append("};\n    },\n");
        }
        return code.Append("};\n").ToString();
    }
}
