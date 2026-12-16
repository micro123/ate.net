using Ate.Components;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

public static partial class VisualRun
{
    // A compiled sweep can contain the same block many times. Bind each call to its own upstream occurrence.
    private sealed class ComponentFlows
    {
        private readonly Dictionary<int,Dictionary<string,TestBinding>> _arguments = [];
        private readonly HashSet<int> _scalars = [];
        private readonly HashSet<(int Index,string Port)> _exports = [];
        private readonly TestRegistry _registry;
        private readonly VisualProject _project;

        internal ComponentFlows(VisualProject project, Instruction[] program, TestRegistry registry)
        {
            _registry = registry;
            _project = project;
            if (project.Libraries == null) return;
            var last = new Dictionary<string,int>();
            foreach (var op in program)
            {
                if (op.Node.Component is { } call)
                {
                    var args = _arguments[op.Index] = [];
                    var node = project.ResolveComponent(call);
                    foreach (var input in node.Inputs)
                    {
                        var link = call.Inputs.SingleOrDefault(b => b.Key == input.Key);
                        if (link?.Source is { Length:>0 } id)
                        {
                            if (!last.TryGetValue(id,out int index)) throw new InvalidDataException($"{op.Node.Title} 未找到上游调用 {id}");
                            if (link.Output == "") _scalars.Add(index);
                            else _exports.Add((index,"out_" + link.Output));
                            args.Add(input.Key,new(TestBindingSource.Output,Name:link.Output == "" ? "signal" : "out_" + link.Output,Step:"n" + index));
                        }
                        else if (link?.Table is { } key)
                            args.Add(input.Key,new(TestBindingSource.Literal,project.Tables!.Single(t => t.Key == key).Receipt()));
                        else args.Add(input.Key,new(TestBindingSource.Literal,ComponentRules.BoundValue(project,input,link)));
                    }
                }
                last[op.Node.Id] = op.Index;
            }
        }

        internal TestParameter[] Scalars(Instruction op) => _scalars.Contains(op.Index)
            ? op.Node.Wave ? [new("signal",TestValueKind.Text,false,Nullable:true)]
                : [new("signal",TestValueKind.Number,false,string.IsNullOrEmpty(op.Node.Unit) ? null : op.Node.Unit,Nullable:true)] : [];

        internal bool Scalar(int index) => _scalars.Contains(index);

        internal void Units(IEnumerable<TestParameter> ports)
        {
            foreach (var p in ports)
            {
                if (p.Unit != null) _registry.RegisterUnit(p.Unit);
                if (p.Element != null) Units([p.Element]);
                if (p.Members != null) Units(p.Members);
            }
        }

        internal TestStepDefinition Publish(Instruction op, Func<ITestStep> factory, TimeSpan timeout)
        {
            var b = op.Node;
            var call = b.Component!;
            var definition = _project.ResolveComponent(call);
            var args = _arguments[op.Index];
            // The engine resolves bindings at the debugger boundary, even when a sweep has already exited.
            // Only skipped producers carry the explicit null marker. Live calls re-check their required schema.
            var inputs = definition.Inputs.Select(i => call.Inputs.Any(c => c.Key == i.Key && c.Table != null)
                ? RecordSet.ReceiptPort(i.Key) : i.Parameter() with
                { Nullable=args[i.Key].Source == TestBindingSource.Output }).ToArray();
            var ports = definition.Outputs.Select(p => p.Type.Port("out_" + p.Key,nullable:true)).Concat(Scalars(op)).ToArray();
            TestParameter[] metadata = [new("node",TestValueKind.Text,false),new("title",TestValueKind.Text,false),
                new("library",TestValueKind.Text,false),new("digest",TestValueKind.Text,false),
                new("basis",TestValueKind.Text,false),new("rules",TestValueKind.Text,false),
                new("extension",TestValueKind.Text,false),new("extensionHash",TestValueKind.Text,false),
                new("component",TestValueKind.Text,false),new("clause",TestValueKind.Text,false),ComponentLine.Schema,ComponentResult.NoticePort,
                new("primaryVerdict",TestValueKind.Text,false),new("label",TestValueKind.Text,false),new("unit",TestValueKind.Text,false),new("value",TestValueKind.Number,false),
                new("low",TestValueKind.Number,false),new("high",TestValueKind.Number,false)];
            Units(inputs);
            Units(ports);
            string type = "component." + op.Index;
            _registry.Register(new(type,1,inputs,[..ports,..metadata],factory));
            string flow = "call." + op.Index + "." + call.Node;
            var plan = _registry.Compile(new()
            {
                Id=flow, Title=b.Title, Inputs=inputs, Main=new()
                {
                    Id="main",Kind=TestNodeKind.Sequence,
                    Children=[new() { Id="evaluate",TypeId=type,Title=definition.Title,Timeout=timeout,
                        Arguments=inputs.ToDictionary(i => i.Name,i => new TestBinding(TestBindingSource.Input,Name:i.Name)) }],
                    // Keep one typed leaf result in the archive. Only connected inspection outputs need
                    // a second provenance node at the subflow boundary.
                    Exports=ports.Where(p => _project.Inspections?.Package != call.Package || p.Name == "signal" ||
                        _exports.Contains((op.Index,p.Name))).ToDictionary(o => o.Name,o => new TestExport("evaluate",o.Name))
                }
            });
            _registry.Publish(plan);
            return new()
            {
                Id="n"+op.Index,Kind=TestNodeKind.Subflow,TypeId=flow,Arguments=args,Title=b.Title,Timeout=timeout,
                DependsOn=args.Values.Where(arg => arg.Step != null).Select(arg => arg.Step!).Distinct().ToArray()
            };
        }
    }

    private static TestStepOutput Skipped(Frame frame, Block block, bool scalar)
    {
        if (!scalar && block.Component == null) return TestStepOutput.Empty;
        var values = new Dictionary<string,TestValue>();
        if (scalar) values["signal"] = TestValue.Null;
        if (block.Component is { } call)
            foreach (var output in frame.Project.ResolveComponent(call).Outputs)
                values["out_" + output.Key] = TestValue.Null;
        return new(values);
    }

    private static async Task<TestStepOutput> InvokeComponent(Frame frame, Block block, TestStepContext context,
        bool scalar, Func<NodeEvent,Task>? notify, CancellationToken token)
    {
        var call = block.Component!;
        var node = frame.Project.ResolveComponent(call);
        var library = frame.Project.Libraries!.Single(l => l.Pin.Id == call.Package).Pin;
        var inputs = new Dictionary<string,TestValue>(context.Inputs);
        var tables = new Dictionary<string,TestValue>();
        foreach (var link in call.Inputs.Where(l => l.Table != null))
        {
            var table = frame.Project.Tables!.Single(t => t.Key == link.Table);
            if (!context.Inputs[link.Key].Equals(table.Receipt())) throw new InvalidDataException("记录表与本次输入凭据不一致");
            inputs[link.Key] = tables[link.Key] = table.Rows;
        }
        foreach (var input in node.Inputs) input.Check(inputs[input.Key]);
        var scope = InspectionSet.Binding(frame.Project,block);
        var inspection = scope == null ? null : InspectionFormats.For(frame.Project,node,scope);
        ComponentResult result;
        if (node.Managed != null)
        {
            var signals = new Dictionary<string,ExtensionSignal>();
            foreach (var port in node.Inputs.Where(i => i.Type.Trace))
            {
                var link = call.Inputs.Single(i => i.Key == port.Key);
                if (!frame.Waves.TryGetValue(link.Source,out var wave) || wave.Unit != port.Type.Unit ||
                    !frame.WaveIds.TryGetValue(link.Source,out var identity) || identity != context.Inputs[port.Key].Text)
                    throw new InvalidDataException($"{block.Title} / {port.Key} 波形来源与本次调用不一致");
                signals.Add(port.Key,new(wave.Unit,wave.StartMs,wave.PeriodMs,Array.AsReadOnly(wave.Values)));
            }
            result = await frame.Extensions.Execute(node,context,signals,tables,inspection,token);
            if (inspection != null) result = InspectionResults.Bind(result,inputs["records"]);
        }
        else if (inspection != null)
        {
            var catalog = frame.Project.Inspections!.Library(frame.Project).Content.Catalog!;
            var adapter = InspectionFormats.Resolve(catalog.Format);
            var calculated = node.Conditions?.Execute(frame.Project,node,call,inputs,token,adapter.ExpectedLabels(inspection.Scope));
            result = adapter.Review(inspection,inputs["records"],calculated,token);
        }
        else result = node.Conditions != null
            ? node.Conditions.Execute(frame.Project,node,call,inputs,token)
            : ComponentRules.Evaluate(node,call,inputs,token);
        result = result.BindReport(node,call,block.Title);
        token.ThrowIfCancellationRequested();
        var fields = new Dictionary<string,TestValue>
        {
            ["node"]=TestValue.String(block.Id), ["title"]=TestValue.String(block.Title),
            ["component"]=TestValue.String(call.Node), ["library"]=TestValue.String(library.ToString()),
            ["digest"]=TestValue.String(library.Digest), ["clause"]=TestValue.String(node.Clause)
        };
        if (scope == null || node.Conditions != null)
            fields["observations"]=TestValue.List(result.Lines.Select(l => l.Encode()));
        if (scope != null)
        {
            fields["basis"] = TestValue.String(scope.Basis);
            fields["rules"] = TestValue.String(scope.Rules);
        }
        if (node.Managed is { } managed)
        {
            fields["extension"] = TestValue.String(managed.ToString());
            fields["extensionHash"] = TestValue.String(managed.Module.Digest);
        }
        if (result.Notices.Length > 0) fields["notices"]=result.EncodeNotices();
        foreach (var (key,item) in result.Values) fields.Add("out_" + key,item);
        double value = 0;
        if (call.Primary != "")
        {
            var primary = result.Values[call.Primary].Fields;
            if (primary["value"].Kind != TestValueKind.Number || primary["verdict"].Text is not ("Pass" or "Fail"))
                throw new InvalidDataException("主输出缺少可供下游使用的判定");
            value = frame.Numbers[block.Id] = primary["value"].Number;
            frame.Passed[block.Id] = primary["verdict"].Text == "Pass";
            fields["primaryVerdict"] = primary["verdict"];
            fields["value"] = TestValue.Numeric(value);
            fields["unit"] = TestValue.String(block.Unit);
            fields["label"] = TestValue.String(block.Title);
            fields["low"] = TestValue.Numeric(block.Low);
            fields["high"] = TestValue.Numeric(block.High);
            if (scalar) fields["signal"] = primary["value"];
        }
        if (notify != null) await notify(new(frame.Station.Id,block,false,value,result.Verdict) { Component=result });
        return new(fields,result.Verdict,result.Diagnostics);
    }
}
