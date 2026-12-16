using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Components;

internal static partial class ComponentRules
{
    internal static bool Judges(BlockKind kind) => kind is BlockKind.Check or BlockKind.ErrorPercent;
    internal static bool Supported(BlockKind kind) => ScalarMath.Binary(kind) || Judges(kind) ||
        kind is BlockKind.Gain or BlockKind.ConvertUnit or BlockKind.Absolute or BlockKind.Report or BlockKind.Constant;
    private static TestValue Static(ComponentDefinition node, ComponentCall call, string name) =>
        call.Inputs.SingleOrDefault(i => i.Key == name)?.Value ?? node.Inputs.Single(p => p.Key == name).Default
        ?? throw new InvalidDataException("缺少参数 " + name);

    private static (double Low,double High) Bounds(ComponentDefinition node, ComponentCall call, Formula formula) =>
        (Static(node,call,formula.Arguments[^2]).Number,Static(node,call,formula.Arguments[^1]).Number);

    private static void CheckParameters(ComponentDefinition node, ComponentCall call)
    {
        foreach (var op in node.Steps.Where(op => Judges(op.Kind)))
        {
            var (low,high) = Bounds(node,call,op);
            if (low > high) throw new InvalidDataException($"{op.Id} 下限不能高于上限");
            if (op.Kind == BlockKind.ErrorPercent && Static(node,call,op.Arguments[1]).Number == 0)
                throw new InvalidDataException($"{op.Id} 参考值不能为零");
        }
    }

    private static void ScalarContract(ComponentDefinition node)
    {
        if (node.Inputs.Any(p => p.Type.Kind != OutputKind.Number) || node.Steps.Length == 0)
            throw new InvalidDataException("算术子流程需要数值输入和计算步骤");
        var units = node.Inputs.ToDictionary(p => p.Key,p => p.Type.Unit);
        var defaults = new ComponentCall("",node.Key,[]);
        foreach (var step in node.Steps)
        {
            if (step?.Arguments == null || !OutputType.Id(step.Id) || !Supported(step.Kind) ||
                step.Unit == null || step.Unit.Length > 64 || step.Arguments.Any(a => a == null || !units.ContainsKey(a)))
                throw new InvalidDataException("不支持的运算或前向引用 " + step?.Id);
            int count = step.Kind switch
            {
                BlockKind.ErrorPercent => 4, BlockKind.Check => 3, BlockKind.Gain => 2,
                _ => ScalarMath.Binary(step.Kind) ? 2 : 1
            };
            if (step.Arguments.Length != count) throw new InvalidDataException(step.Id + " 输入数量错误");
            string Unit(int i) => units[step.Arguments[i]];
            void Parameter(int i,string unit)
            {
                if (Unit(i) != unit || !node.Inputs.Any(p => p.Key == step.Arguments[i] && p.Default != null))
                    throw new InvalidDataException($"{step.Id} 参数 {step.Arguments[i]} 需要 {unit} 默认值");
            }
            string result = Unit(0);
            if (ScalarMath.Binary(step.Kind)) result = ScalarMath.Unit(step.Kind,result,Unit(1));
            if (step.Kind == BlockKind.Gain) Parameter(1,"1");
            if (step.Kind == BlockKind.Constant) Parameter(0,result);
            if (step.Kind == BlockKind.ErrorPercent) { Parameter(1,result); result = "%"; }
            if (step.Kind == BlockKind.ConvertUnit)
            {
                if (ScalarMath.Factor(result,step.Unit) == null) throw new InvalidDataException("不能换算 " + step.Id);
                result = step.Unit;
            }
            if (Judges(step.Kind)) { Parameter(count-2,result); Parameter(count-1,result); }
            if (result != step.Unit || !units.TryAdd(step.Id,result))
                throw new InvalidDataException($"{step.Id} 键重复或输出单位应为 {result}");
        }
        CheckParameters(node,defaults);
        foreach (var port in node.Outputs)
        {
            var step = node.Steps.SingleOrDefault(s => s.Id == port.From) ?? throw new InvalidDataException("未连接输出 " + port.Key);
            if (port.Type.Unit != step.Unit || port.Type.Kind != (Judges(step.Kind) ? OutputKind.Measurement : OutputKind.Number) ||
                Effective(node,defaults,port).Limits != port.Type.Limits)
                throw new InvalidDataException($"{port.Key} 输出类型、单位或限值与内部步骤不一致");
        }
        if (node.Steps.Any(s => Judges(s.Kind) && !node.Outputs.Any(p => p.From == s.Id &&
            node.Report.Any(c => c.Output == p.Key && c.Path == ""))))
            throw new InvalidDataException("请公开每项判定的结果");
    }

    internal static ComponentResult Evaluate(ComponentDefinition node, ComponentCall call,
        IReadOnlyDictionary<string,TestValue> inputs, CancellationToken token)
    {
        var numbers = inputs.ToDictionary(p => p.Key,p => p.Value.Number);
        var units = node.Inputs.ToDictionary(p => p.Key,p => p.Type.Unit);
        var values = new Dictionary<string,TestValue>();
        var verdicts = new List<TestVerdict>();
        foreach (var step in node.Steps)
        {
            token.ThrowIfCancellationRequested();
            double Arg(int i) => numbers[step.Arguments[i]];
            double a = Arg(0);
            double number = step.Kind switch
            {
                BlockKind.ConvertUnit => a * ScalarMath.Factor(units[step.Arguments[0]],step.Unit)!.Value,
                BlockKind.Gain => a * Arg(1),
                BlockKind.Absolute => Math.Abs(a),
                BlockKind.ErrorPercent => 100 * (a - Arg(1)) / Arg(1),
                _ when ScalarMath.Binary(step.Kind) => ScalarMath.Apply(step.Kind,a,Arg(1)),
                _ => a
            };
            if (!double.IsFinite(number)) throw new InvalidDataException(step.Id + " 计算结果无效");
            numbers.Add(step.Id,number);
            units.Add(step.Id,step.Unit);
            if (Judges(step.Kind))
            {
                var (low,high) = Bounds(node,call,step);
                var result = number >= low && number <= high ? TestVerdict.Pass : TestVerdict.Fail;
                verdicts.Add(result);
                values.Add(step.Id,OutputCell.Measure(number,step.Unit,result,reason:FormattableString.Invariant($"[{low:G}, {high:G}]")));
            }
            else values.Add(step.Id,Numeric(number,step.Unit));
        }
        var outputs = node.Outputs.ToDictionary(o => o.Key,o => values[o.From]);
        return new(outputs,ComponentResult.Overall(verdicts));
    }

    internal static TestValue Numeric(double number,string unit) => TestValue.Numeric(number,unit == "" ? null : unit);
}
