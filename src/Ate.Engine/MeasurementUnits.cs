using System.Collections.Frozen;
using SimpleSharp.Values;

namespace Ate;

// Aliases belong to the file format. Never replace a saved spelling or relax port matching.
internal static class MeasurementUnits
{
    private static readonly string[] VisualNames =
        ["mV","V","kV","mA","A","kA","mW","W","kW","MW","var","kvar","Mvar","Wh","kWh","MWh",
         "Hz","kHz","MHz","µs","ms","s","min","h","1","%","Ω","kΩ","MΩ"];

    private static readonly FrozenDictionary<string, UnitDefinition> Visual =
        VisualNames.ToFrozenDictionary(name => name, Resolve, StringComparer.Ordinal);
    private static readonly FrozenDictionary<string, UnitDefinition> Script =
        new[] { "A","V","mA","mV","W","mW","Hz","Ohm","%","°C","s","ms","us","kHz" }
            .ToFrozenDictionary(name => name, Resolve, StringComparer.Ordinal);

    private static UnitDefinition Resolve(string text) => EngineeringUnits.Catalog.Get(text switch
    {
        "1" => "one", "%" => "percent", "Ω" => "Ohm", "kΩ" => "kOhm", "MΩ" => "MOhm",
        "µs" => "us", "°C" => "degC", _ => text
    });

    internal static bool ScriptUnit(string? name) => name is "count" or "°C/s" or "dB" or "dBV" or "deg" or "rad" or "V/V"
        || name != null && Script.ContainsKey(name);

    internal static string[] Options() => [.. VisualNames];

    // Precompute once. Preserve the historical binary64 quotient for existing project thresholds.
    private static readonly FrozenDictionary<(string, string), double> Scales =
        (from a in Visual from b in Visual
         where a.Value.DimensionId == b.Value.DimensionId && a.Value.Kind == b.Value.Kind
         select (a.Key, Target: b.Key, Factor: a.Value.ScaleToBase.ToFloat64() / b.Value.ScaleToBase.ToFloat64()))
        .ToFrozenDictionary(p => (p.Key, p.Target), p => p.Factor);

    internal static double? Factor(string from, string to) =>
        Scales.TryGetValue((from, to), out double factor) ? factor : null;

    // Only the legacy set of inferred symbols is part of the visual format. A new rule that
    // changes a label or scales an operand needs an explicit migration of the saved graph.
    internal static string Derived(string left, string right, bool divide)
    {
        var result = divide ? EngineeringUnits.Divide(left, right) : EngineeringUnits.Multiply(left, right);
        if (result.Factor != ExactNumber.One) throw new InvalidDataException("需要显式单位换算");
        return result.Unit.Symbol;
    }
}
