using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.DeviceSdk;

public sealed record DeviceOption(double Value, string Title);

/// <summary>One method in a series contract. Required methods cannot be removed by a model.</summary>
public sealed record DeviceOperation(string Method, double? Minimum = null, double? Maximum = null,
    int? Decimals = null, bool Required = false, double? Initial = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<DeviceOption> Options = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<string> OnlyOn = default)
{
    private void CheckNumber(double value)
    {
        if (!double.IsFinite(value) || Minimum == null || Maximum == null || value < Minimum || value > Maximum)
            throw new InvalidDataException($"{Method} 的值 {value} 超出 {Minimum} 至 {Maximum} 的范围。");
        if (Decimals is int digits && Math.Round(value, digits) != value)
            throw new InvalidDataException($"{Method} 最多支持 {digits} 位小数。");
    }

    public void Check(double value)
    {
        CheckNumber(value);
        if (!Options.IsDefaultOrEmpty && !Options.Any(o => o.Value == value))
            throw new InvalidDataException($"{Method} 不支持 {value}，可选值为 {string.Join("、",Options.Select(o => o.Value))}。");
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Method) || Method.Length > 64 || Method.Any(char.IsControl) ||
            (Minimum == null) != (Maximum == null) || Decimals is < 0 or > 15 || Minimum == null && Decimals != null)
            throw new InvalidDataException($"系列动作 {Method} 的名称或约束无效。");
        if (Minimum != null)
        {
            CheckNumber(Minimum.Value);
            CheckNumber(Maximum!.Value);
        }
        if (!Options.IsDefault)
        {
            var values = new HashSet<double>();
            var titles = new HashSet<string>(StringComparer.Ordinal);
            if (Options.Length is 0 or > 64) throw new InvalidDataException($"{Method} 需要 1 至 64 个选项。");
            foreach (var option in Options)
            {
                if (option == null || string.IsNullOrWhiteSpace(option.Title) || option.Title.Length > 32 ||
                    option.Title.Trim() != option.Title || option.Title.Any(char.IsControl) ||
                    !titles.Add(option.Title) || !values.Add(option.Value))
                    throw new InvalidDataException($"{Method} 的选项值或名称无效或重复。");
                CheckNumber(option.Value);
            }
        }
        if (Initial != null) Check(Initial.Value);
    }

    internal DeviceOperation Restrict(DeviceLimit limit)
    {
        double? low = limit.Minimum ?? Minimum, high = limit.Maximum ?? Maximum;
        if ((limit.Minimum == null) != (limit.Maximum == null) || low == null || high == null ||
            !(low >= Minimum && high <= Maximum && low <= high) ||
            limit is { Minimum:null, Allowed:null, Initial:null })
            throw new InvalidDataException($"{Method} 的型号参数必须在系列范围内。");
        CheckNumber(low.Value);
        CheckNumber(high.Value);
        var options = Options;
        if (!Options.IsDefault || limit.Allowed != null)
        {
            var choices = limit.Allowed?.ToHashSet();
            if (Options.IsDefault || choices?.Count != limit.Allowed?.Length)
                throw new InvalidDataException($"{Method} 的选项重复或未声明。");
            options = [..Options.Where(o => o.Value >= low && o.Value <= high && (choices == null || choices.Contains(o.Value)))];
            if (options.IsEmpty || choices != null && options.Length != choices.Count)
                throw new InvalidDataException($"{Method} 的型号选项为空或超出范围。");
        }
        var result = this with { Minimum = low, Maximum = high, Options = options, Initial = limit.Initial ?? Initial };
        if (result.Initial is double initial) result.Check(initial);
        return result;
    }
}

public sealed record DeviceLimit(string Method, double? Minimum = null, double? Maximum = null,
    double[]? Allowed = null, double? Initial = null);

/// <summary>The differences from a common contract. Compiling a family copies all mutable input.</summary>
public sealed record DeviceModel(string Id, string Title, string[] Disabled, DeviceLimit[] Limits);

/// <summary>Effective methods of a model, in the declaration order of the common contract.</summary>
public sealed class ModelCapabilities
{
    private readonly FrozenDictionary<string, DeviceOperation> _byName;
    public string Id { get; }
    public string Title { get; }
    public ImmutableArray<DeviceOperation> Operations { get; }
    public string Digest { get; }

    internal ModelCapabilities(DeviceModel model, ImmutableArray<DeviceOperation> operations)
    {
        Id = model.Id;
        Title = model.Title;
        Operations = operations;
        _byName = operations.ToFrozenDictionary(op => op.Method, StringComparer.Ordinal);
        Digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Id, Operations })));
    }

    public bool Supports(string method) => _byName.ContainsKey(method);

    public DeviceOperation Require(string method) => _byName.TryGetValue(method, out var op) ? op :
        throw new InvalidDataException($"型号 {Title}（{Id}）不支持动作 {method}。");

    public void Check(string method, double? input = null)
    {
        var op = Require(method);
        if (input is double value) op.Check(value);
        else if (op.Minimum != null) throw new InvalidDataException($"{method} 缺少数值参数。");
    }
}

/// <summary>Shared by the authoring tools, preflight, driver and simulator. No IO or registration.</summary>
public sealed class DeviceFamily
{
    /// <summary>Full declared contract, retaining explicit ownership of model-specific operations.</summary>
    public ImmutableArray<DeviceOperation> Operations { get; }
    public ImmutableArray<ModelCapabilities> Models { get; }
    public ImmutableArray<DeviceOperation> Common { get; }

    public static bool ValidId(string? id) => id is { Length: > 0 and <= 32 } &&
        id[0] is >= 'a' and <= 'z' && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    public ModelCapabilities Resolve(string? id) => Models.FirstOrDefault(model => model.Id == id) ??
        throw new InvalidDataException($"请指定当前系列已声明的设备型号，收到 {id ?? "空"}。");

    public DeviceFamily(IReadOnlyList<DeviceOperation> operations, IReadOnlyList<DeviceModel> models)
    {
        if (operations is not { Count: > 0 and <= 256 } || models is not { Count: > 0 and <= 16 })
            throw new InvalidDataException("系列需要 1 至 256 个方法和 1 至 16 个型号。");
        var contract = new Dictionary<string, DeviceOperation>(StringComparer.Ordinal);
        foreach (var op in operations)
        {
            if (op == null) throw new InvalidDataException("系列动作不能为空。");
            op.Validate();
            if (!contract.TryAdd(op.Method, op)) throw new InvalidDataException($"系列动作 {op.Method} 重复。");
            if (!op.OnlyOn.IsDefault && (op.Required || op.OnlyOn.Length == 0 ||
                op.OnlyOn.Distinct().Count() != op.OnlyOn.Length ||
                op.OnlyOn.Any(id => !ValidId(id) || !models.Any(m => m?.Id == id))))
                throw new InvalidDataException($"专属动作 {op.Method} 的型号名单无效，受保护的动作不能裁减。");
        }

        Operations = [..operations];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var titles = new HashSet<string>(StringComparer.Ordinal);
        var compiled = ImmutableArray.CreateBuilder<ModelCapabilities>(models.Count);
        foreach (var model in models)
        {
            if (model == null || !ValidId(model.Id) || !ids.Add(model.Id) || string.IsNullOrWhiteSpace(model.Title) ||
                model.Title != model.Title.Trim() || model.Title.Length > 48 || model.Title.Any(char.IsControl) ||
                !titles.Add(model.Title) || model.Disabled == null || model.Limits == null ||
                model.Disabled.Length + model.Limits.Length > contract.Count)
                throw new InvalidDataException($"型号 {model?.Id} 的标识、名称或约束无效或重复。");
            var enabled = new Dictionary<string, DeviceOperation>(StringComparer.Ordinal);
            foreach (var op in contract.Values)
                if (op.OnlyOn.IsDefault || op.OnlyOn.Contains(model.Id))
                    enabled.Add(op.Method, op with { OnlyOn = default });
            foreach (var name in model.Disabled)
                if (name == null || !enabled.Remove(name, out var op) || op.Required || !contract[name].OnlyOn.IsDefault)
                    throw new InvalidDataException($"型号 {model.Id} 不能停用动作 {name}。");
            var limited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var limit in model.Limits)
            {
                if (limit?.Method == null || !enabled.TryGetValue(limit.Method, out var op) ||
                    !limited.Add(limit.Method))
                    throw new InvalidDataException($"型号 {model.Id} 的动作限制 {limit?.Method} 无效或重复。");
                try { enabled[limit.Method] = op.Restrict(limit); }
                catch (InvalidDataException e) { throw new InvalidDataException($"型号 {model.Id} · {e.Message}",e); }
            }
            if (enabled.Count == 0) throw new InvalidDataException($"型号 {model.Id} 没有可用动作。");
            compiled.Add(new(model, [..enabled.Values]));
        }
        Models = compiled.MoveToImmutable();
        var shared = ImmutableArray.CreateBuilder<DeviceOperation>();
        foreach (var op in Operations)
        {
            if (!Models.Any(m => m.Supports(op.Method))) throw new InvalidDataException($"没有型号支持 {op.Method}。");
            if (!Models.All(m => m.Supports(op.Method))) continue;
            var min = Models.Max(m => m.Require(op.Method).Minimum);
            var max = Models.Min(m => m.Require(op.Method).Maximum);
            if (min > max) continue;
            var options = op.Options;
            if (!options.IsDefault)
            {
                options = [..options.Where(o => Models.All(m => m.Require(op.Method).Options.Contains(o)))];
                if (options.IsEmpty) continue;
            }
            var initial = Models[0].Require(op.Method).Initial;
            if (!Models.All(m => m.Require(op.Method).Initial == initial)) initial = null;
            shared.Add(op with { Minimum = min, Maximum = max, Initial = initial, Options = options, OnlyOn = default });
        }
        Common = shared.ToImmutable();
    }
}
