namespace Ate.Visual;

public static class ScalarMath
{
    private static readonly (string[] Names, double[] Scale)[] Families =
    [
        (["mV", "V", "kV"], [.001, 1, 1000]), (["mA", "A", "kA"], [.001, 1, 1000]),
        (["mW", "W", "kW", "MW"], [.001, 1, 1000, 1e6]), (["var", "kvar", "Mvar"], [1, 1000, 1e6]),
        (["Wh", "kWh", "MWh"], [1, 1000, 1e6]), (["Hz", "kHz", "MHz"], [1, 1000, 1e6]),
        (["µs", "ms", "s", "min", "h"], [1e-6, .001, 1, 60, 3600]), (["1", "%"], [1, .01]),
        (["Ω", "kΩ", "MΩ"], [1, 1000, 1e6])
    ];

    public static string[] Units => Families.SelectMany(f => f.Names).ToArray();
    public static double? Factor(string from, string to)
    {
        foreach (var family in Families)
        {
            int i = Array.IndexOf(family.Names, from);
            int j = Array.IndexOf(family.Names, to);
            if (i >= 0 && j >= 0) return family.Scale[i] / family.Scale[j];
        }
        return null;
    }

    public static bool Binary(BlockKind kind) => kind is BlockKind.Add or BlockKind.Subtract or
        BlockKind.Multiply or BlockKind.Divide or BlockKind.Ratio or BlockKind.Lesser or BlockKind.Greater;

    public static string Formula(BlockKind kind) => kind switch
    {
        BlockKind.Add => "A + B", BlockKind.Subtract => "A − B", BlockKind.Multiply => "A × B",
        BlockKind.Divide => "A ÷ B", BlockKind.Ratio => "A ÷ B × 100", BlockKind.Lesser => "min(A, B)",
        BlockKind.Greater => "max(A, B)", BlockKind.Absolute => "|A|",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static string Expression(Block node, IReadOnlyList<Block> prior)
    {
        int remaining = 14;
        string Input(string? id)
        {
            if (string.IsNullOrEmpty(id)) return "?";
            var operand = prior.First(b => b.Id == id);
            if (!Binary(operand.Kind) || --remaining < 0) return operand.Title;
            return "(" + Expand(operand) + ")";
        }
        string Expand(Block b)
        {
            string a = Input(b.Input), right = Input(b.InputB);
            return b.Kind switch
            {
                BlockKind.Lesser => $"min({a}, {right})", BlockKind.Greater => $"max({a}, {right})",
                _ => a + Formula(b.Kind)[1..].Replace("B", right)
            };
        }
        return Expand(node);
    }

    // Preserve the scale. Do not silently turn kW / W into a dimensionless ratio.
    public static string Unit(BlockKind kind, string a, string b) => kind switch
    {
        BlockKind.Multiply => (a, b) switch
        {
            ("1", _) => b, (_, "1") => a,
            ("V","A") or ("A","V") => "W", ("kV","A") or ("A","kV") => "kW",
            ("W","h") or ("h","W") => "Wh", ("kW","h") or ("h","kW") => "kWh",
            _ => $"{a}·{b}"
        },
        BlockKind.Divide => (a, b) switch
        {
            _ when a == b => "1", (_, "1") => a,
            ("V","A") => "Ω", ("W","V") => "A", ("W","A") => "V",
            ("Wh","h") => "W", ("kWh","h") => "kW",
            _ => $"{a}/({b})"
        },
        _ when a != b => throw new InvalidDataException($"输入单位不一致，A 为 {a}，B 为 {b}"),
        BlockKind.Ratio => "%",
        _ => a
    };

    public static Block Connect(Block target, string first, string? second, IReadOnlyList<Block> blocks)
    {
        var next = target with { Input = first, InputB = second };
        if (first != "" && Signals.WaveInput(target.Kind))
            return next with { Unit = target.Kind == BlockKind.Spectrum ? "Hz" : blocks.First(b => b.Id == first).Unit };
        if (!Binary(target.Kind) || first == "" || second == null) return next;
        string unit = Unit(target.Kind, blocks.First(b => b.Id == first).Unit, blocks.First(b => b.Id == second).Unit);
        if (unit.Length > 32) throw new InvalidDataException("计算结果单位过长，请检查量纲");
        return next with { Unit = unit };
    }

    internal static double Apply(BlockKind kind, double a, double b) => kind switch
    {
        BlockKind.Add => a + b, BlockKind.Subtract => a - b, BlockKind.Multiply => a * b,
        BlockKind.Divide or BlockKind.Ratio when b == 0 => throw new InvalidDataException("输入 B 为零，无法相除"),
        BlockKind.Divide => a / b, BlockKind.Ratio => a / b * 100,
        BlockKind.Lesser => Math.Min(a, b), BlockKind.Greater => Math.Max(a, b),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
