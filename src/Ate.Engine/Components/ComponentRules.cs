using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Components;

internal static partial class ComponentRules
{
    internal static void Contract(ComponentDefinition node)
    {
        if (!OutputType.Id(node.Key) || !LibraryFile.Caption(node.Title) || node.Stations is not (0 or 1 or 4) ||
            node.Clause == null || node.Clause != "" && !LibraryFile.Caption(node.Clause) ||
            node.Inputs is not { Length:<=64 } || node.Outputs is not { Length:>=1 and <=32 } ||
            node.Steps is not { Length:<=256 } || node.Report is not { Length:<=64 } ||
            node.Report.Any(c => c == null) || node.Report.DistinctBy(c => (c.Output,c.Path)).Count() != node.Report.Length ||
            node.Inputs.Any(p => p?.Type == null || !OutputType.Id(p.Key) || !LibraryFile.Caption(p.Title)) ||
            node.Outputs.Any(p => p?.Type == null || !OutputType.Id(p.Key) || !LibraryFile.Caption(p.Title) ||
                !OutputType.Id(p.From) || p.Key is "reading" or "values" or "wave") ||
            node.Inputs.DistinctBy(p => p.Key).Count() != node.Inputs.Length ||
            node.Outputs.DistinctBy(p => p.Key).Count() != node.Outputs.Length)
            throw new InvalidDataException("公开接口、条款、工位数或节点规模无效");
        foreach (var p in node.Inputs)
        {
            p.Type.Validate();
            if (p.Minimum > p.Maximum || (p.Minimum != null || p.Maximum != null) && p.Type.Kind != OutputKind.Number ||
                p.Minimum is { } lo && !double.IsFinite(lo) || p.Maximum is { } hi && !double.IsFinite(hi))
                throw new InvalidDataException($"{p.Title} 参数约束无效");
            if (p.Default != null)
            {
                if (p.Type.Kind is not (OutputKind.Number or OutputKind.Boolean or OutputKind.Choice))
                    throw new InvalidDataException("包默认值只允许数值、开关和枚举，工况、通道和记录须由工程提供");
                p.Check(p.Default);
            }
        }
        foreach (var p in node.Outputs) ViewContract.CheckPublicTypes(p.Type);
        if (node.UseViewByDefault && (!node.Public || node.View?.Inputs is not { Length:1 }))
            throw new InvalidDataException("默认组合模板必须绑定公开节点的一个输出");
        if (node.View is { } view)
        {
            view.Validate();
            var ports = view.Inputs.Select(input =>
            {
                var output = node.Outputs.SingleOrDefault(p => p.Key == input.Key);
                if (output == null || !input.Accepts(output.Type))
                    throw new InvalidDataException("配套视图输入未对应公开输出 " + input.Key);
                return input.Port with { Type=output.Type.PublicType() };
            });
            // The authoring template can describe an older revision of the same type. Resolve every
            // referenced field, unit and linked column against the actual output before distribution.
            new ViewPage(view.Key,view.Name,view.Views).RequireValid(ports);
        }
        foreach (var column in node.Report)
        {
            var port = node.Outputs.SingleOrDefault(o => o.Key == column?.Output);
            if (column == null || port == null || !LibraryFile.Caption(column.Label) || column.Path == null)
                throw new InvalidDataException("报告字段无效");
            var type = port.Type;
            if (column.Path != "")
                foreach (var part in column.Path.Split('.')) type = type.Field(part).Type;
            if (!type.Numeric && type.Kind is not (OutputKind.Text or OutputKind.Status or OutputKind.Verdict))
                throw new InvalidDataException("报告列需要读数或文字");
        }
        if (node.Checklist)
        {
            if (node.Managed != null || node.Conditions != null || node.Steps.Length != 0 ||
                node.Inputs is not [{ Key:"records",Type.Kind:OutputKind.Table }] || node.Outputs.Length != 1)
                throw new InvalidDataException("检查单节点不允许附加算法");
        }
        else if (node.Managed != null) node.Managed.Check(node);
        else if (node.Conditions != null) node.Conditions.Check(node);
        else ScalarContract(node);
    }

    internal static void CheckCalls(VisualProject project)
    {
        var disabled = project.DisabledSteps();
        foreach (var block in project.Blocks.Where(b => b.Component != null && !disabled.Contains(b.Id)))
        {
            var call = block.Component!;
            try
            {
                var node = project.ResolveComponent(call);
                if (node.Stations != 0 && node.Stations != project.Operation.Order.Length)
                    throw new InvalidDataException($"要求 {node.Stations} 个工位，与当前方案冲突");
                foreach (var pin in node.Inputs)
                {
                    var binding = call.Inputs.SingleOrDefault(i => i.Key == pin.Key);
                    if (binding?.Source is { Length:>0 } source)
                    {
                        if (pin.Default != null) throw new InvalidDataException("静态参数不可连接测量值 " + pin.Key);
                        var prior = Candidates(project,block,pin).FirstOrDefault(p => p.Instance == source && p.Output == binding.Output);
                        if (prior == null) throw new InvalidDataException($"{pin.Key} 缺少作用域内的 {pin.Type.Identity} {pin.Type.Unit} 上游输入 {source}.{binding.Output}");
                    }
                    else pin.Check(BoundValue(project,pin,binding));
                    if (node.Managed != null && pin.Type.Trace && binding?.Source is not { Length:>0 })
                        throw new InvalidDataException($"{pin.Title} 需要本次运行的上游波形");
                    if ((node.Conditions?.Input == pin.Key || node.Managed != null && pin.Type.Kind == OutputKind.Table)
                        && binding?.Table == null)
                        throw new InvalidDataException($"{pin.Title} 需要冻结的工程记录表");
                }
                var resolved = Resolve(project,block);
                if (resolved.Unit != block.Unit) throw new InvalidDataException("主输出单位已变化，请重绑");
                CheckParameters(node,call);
                node.Conditions?.CheckBinding(project,node,call);
                if (InspectionSet.Binding(project,block) == null && node.Checklist)
                    throw new InvalidDataException("检查单节点需要检测目录和证据范围");
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException($"{block.Title} ({block.Id}) / {call.Package}.{call.Node} / {e.Message}",e);
            }
        }
    }

    internal static TestValue BoundValue(VisualProject project,Inlet pin,Connection? binding)
    {
        if (binding?.Table is { } key)
        {
            var table = project.Tables?.FirstOrDefault(t => t.Key == key);
            if (table == null || !SameType(table.Type,pin.Type))
                throw new InvalidDataException($"{pin.Title} 缺少兼容记录表 {key}");
            return table.Rows;
        }
        return binding?.Value ?? pin.Default ?? throw new InvalidDataException($"缺少输入 {pin.Title} ({pin.Key})");
    }

    internal static IEnumerable<OutputPort> Candidates(VisualProject project, Block block, Inlet pin)
    {
        var scope = new HashSet<string> { "", block.Parent };
        var prior = project.Blocks.TakeWhile(b => b.Id != block.Id).ToArray();
        foreach (var b in prior.Reverse())
            if (scope.Contains(b.Id)) scope.Add(b.Parent);
        var disabled = project.DisabledSteps();
        foreach (var b in prior)
        {
            if (!scope.Contains(b.Parent) || b.Loop && !scope.Contains(b.Id) || disabled.Contains(b.Id)) continue;
            if (b.Wave && SameType(pin.Type,OutputType.Channel(b.Unit)))
                yield return new(b.Id,"",b.Title,pin.Type);
            if (b.HasOutput && !b.Wave && b.Kind != BlockKind.Wait && pin.Type.Kind == OutputKind.Number &&
                pin.Type.Unit == b.Unit && pin.Type.Owner == "ate" && pin.Type.Key == "number" && pin.Type.Version == 1)
                yield return new(b.Id,"",b.Title,pin.Type);
            if (b.Component == null || pin.Type.Trace) continue;
            foreach (var port in project.ResolveComponent(b.Component).Outputs)
                if (SameType(port.Type,pin.Type)) yield return new(b.Id,port.Key,b.Title + " · " + port.Title,port.Type);
        }
    }

    // Execution ports carry complete values. Match fields by key, never by presentation order.
    // Nested public type identity matters even where the engine represents both values as text.
    internal static bool SameType(OutputType a, OutputType b)
    {
        if (ValueSignature.Of(a) != ValueSignature.Of(b) || a.RowKey != b.RowKey || a.StableRows != b.StableRows ||
            (a.Element == null) != (b.Element == null) || a.Element != null && !SameType(a.Element,b.Element!) ||
            a.Choices?.Length != b.Choices?.Length ||
            a.Choices != null && !a.Choices.ToHashSet(StringComparer.Ordinal).SetEquals(b.Choices!) ||
            a.Fields?.Length != b.Fields?.Length) return false;
        if (a.Fields == null) return true;
        var fields=b.Fields!.ToDictionary(f => f.Key);
        foreach (var f in a.Fields)
            if (!fields.TryGetValue(f.Key,out var other) || f.Nullable != other.Nullable ||
                f.Required != other.Required || f.Public != other.Public || f.Sensitive != other.Sensitive ||
                !SameType(f.Type,other.Type)) return false;
        return true;
    }

    internal static void Shape(VisualProject project, Block block)
    {
        if (block.Kind != BlockKind.Component)
        {
            if (block.Component != null) throw new InvalidDataException("仅组合节点可以引用组件包");
            return;
        }
        if (block.Component is not { Inputs.Length:<=64 } call || call.Primary == null ||
            block.Input != "" || block.InputB != null || block.Device != "" || block.Code != "" || block.Spec != "" ||
            block.Values != "" || call.Inputs.Any(i => i == null || i.Source == null || i.Output == null ||
                (i.Source == "" ? 0 : 1) + (i.Value == null ? 0 : 1) + (i.Table == null ? 0 : 1) != 1 ||
                i.Source == "" && i.Output != "" || i.Table != null && !OutputType.Id(i.Table)) ||
            call.Inputs.DistinctBy(i => i.Key).Count() != call.Inputs.Length)
            throw new InvalidDataException($"{block.Title} 组件实例或连线格式无效");
        var node = project.ResolveComponent(call);
        if (call.Inputs.Any(i => !node.Inputs.Any(p => p.Key == i.Key)) ||
            call.Primary != "" && !node.Outputs.Any(p => p.Key == call.Primary && p.Type.Kind == OutputKind.Measurement))
            throw new InvalidDataException($"{block.Title} 输入或主输出不存在");
    }

    internal static Block Resolve(VisualProject project, Block block)
    {
        if (block.Component is not { Primary.Length:>0 } call) return block;
        var node = project.ResolveComponent(call);
        var output = node.Outputs.Single(o => o.Key == call.Primary);
        var type = Effective(node,call,output);
        if (type.Limits is not { Low:double low, High:double high })
            throw new InvalidDataException($"{block.Title} 主输出需要完整判据");
        return block with { Unit=type.Unit, Low=low, High=high };
    }

    internal static OutputType Effective(ComponentDefinition node, ComponentCall call, Outlet output)
    {
        if (node.Conditions is { } program)
        {
            var choice = Static(node,call,program.Selector).Text;
            var limit = program.Limits.SingleOrDefault(l => l.Choice == choice);
            if (limit == null) return output.Type;
            return output.Type with
            {
                Fields=output.Type.Fields!.Select(f =>
                    program.Groups.SingleOrDefault(g => g.Key == f.Key) is { } group
                        ? f with { Type=f.Type with { Limits=group.LowerBound ? new(limit.Limit) : new(null,limit.Limit) } }
                        : f).ToArray()
            };
        }
        var op = node.Steps.SingleOrDefault(s => s.Id == output.From);
        if (op == null || !Judges(op.Kind)) return output.Type;
        var (low,high) = Bounds(node,call,op);
        return output.Type with { Limits = new(low,high) };
    }
}
