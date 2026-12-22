using System.Text.Json;
using System.Text.Json.Serialization;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using MethodLibraries = Ate.Components.MethodLibraries;

namespace Ate.Visual;

[JsonConverter(typeof(JsonStringEnumConverter<ValueAccess>))]
public enum ValueAccess { Variable, Constant, ReadOnly }

[JsonConverter(typeof(JsonStringEnumConverter<ValueUpdate>))]
public enum ValueUpdate { Set, Add, Max, Min, CompareExchange }

public sealed record ProgramValue(string Id, string Type = "number", string Unit = "", string Initial = "",
    ValueAccess Access = ValueAccess.Variable, double? Min = null, double? Max = null, bool Writable = false,
    bool Sensitive = false)
{
    internal bool Structured => Type is "array" or "record" or "artifact";
    internal TestValueKind Kind => Type switch
    {
        "number"=>TestValueKind.Number,"boolean"=>TestValueKind.Boolean,"text"=>TestValueKind.Text,
        "array"=>TestValueKind.Array,"record"=>TestValueKind.Record,"artifact"=>TestValueKind.Artifact,
        _=>throw new InvalidDataException(Id+" 类型无效")
    };
    internal object Evaluate(string source,Func<string,object> read)
    {
        if(!Structured) return new Formula(source,read,true).Evaluate(Type);
        if(string.IsNullOrWhiteSpace(source) || source.Length>4096) throw new InvalidDataException(Id+" 值为空或过长");
        if(!source.StartsWith('[') && !source.StartsWith('{')) return read(source);
        try
        {
            using var doc=JsonDocument.Parse(source,new JsonDocumentOptions{MaxDepth=2});
            var root=doc.RootElement;
            if(Type=="array") return TestValue.List(root.EnumerateArray().Select(n=>TestValue.Numeric(n.GetDouble(),Unit==""?null:Unit)));
            if(Type=="record") return TestValue.Record(root.EnumerateObject().Select(f=>
                KeyValuePair.Create(f.Name,TestValue.Numeric(f.Value.GetDouble()))));
        }
        catch(Exception e) when(e is ArgumentException or JsonException or InvalidOperationException or FormatException)
        { throw new InvalidDataException(Id+" 需要有限数值数组或数值记录",e); }
        throw new InvalidDataException("产物引用只能来自本次采集");
    }
    internal object Sample => Type switch { "number" => 1d, "boolean" => true, "text" => "", _ => throw new InvalidDataException(Id + " 类型无效") };
    internal void Check(object value)
    {
        if(Structured)
        {
            if(value is not TestValue data || data.Kind!=Kind ||
                data.Items.Any(i=>i.Kind!=TestValueKind.Number || (i.Unit??"")!=Unit) ||
                data.Fields.Any(f=>!Formula.Identifier(f.Key) || f.Value.Kind!=TestValueKind.Number))
                throw new InvalidDataException(Id+" 结构或单位无效");
            return;
        }
        if (Formula.TypeName(value) != Type || value is double n && (!double.IsFinite(n) || n < Min || n > Max) ||
            value is string { Length: >256 }) throw new InvalidDataException(Id + " 类型、范围或长度无效");
    }
}

public sealed record ProgramStep(Block Node, string Expression = "", string Target = "", ValueUpdate Update = ValueUpdate.Set,
    string Method = "", Dictionary<string,string>? Arguments = null, Dictionary<string,string>? Results = null,
    Dictionary<string,string>? Roles = null, bool StopOnFail = false, string Expected = "", string Specification = "",
    int Revision = 1, Dictionary<string,string>? Variables = null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool DeviceScope { get; init; }

    public static ProgramStep Call(string id, string title, string method, Dictionary<string,string>? args = null) =>
        new(new(id,BlockKind.Group,title), Method:method, Arguments:args);
}

public sealed record ItemMethod(string Id, string Title, ProgramStep[] Body, ProgramValue[] Inputs,
    ProgramValue[] Outputs, ProgramValue[] Locals, string[] Reads, string[] Writes, string[] Cleanup, int Version = 1)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Library { get; init; }
}

public sealed record ProgramConstraint(string Title, string Condition, bool Environment = false);
public sealed record TestEnvironment(ProgramValue[] Globals, ProgramValue[] Station, ResourceRule[] Resources,
    string[] Initialize, string[] Fault, string[] Close, ProgramConstraint[] Constraints)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public bool Segmented { get; init; }
    public static TestEnvironment Empty => new([],[],[],[],[],[],[]);
}
public sealed record ProductFlow(string Title, ProgramStep[] Setup, ProgramStep[] Main, Block[] Fault, Block[] Cleanup);
public sealed record TestProgram(TestEnvironment Environment, ProductFlow Flow, ItemMethod[] Items)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public ProductFlow[]? OtherFlows { get; init; }

    internal bool NestedCalls => (Flow?.Setup??[]).Concat(Flow?.Main??[])
        .Any(s=>s?.Method is { Length:>0 } && s.Node?.Parent is { Length:>0 });

    internal bool UsesStructuredValues => (Environment?.Globals??[]).Concat(Environment?.Station??[])
        .Concat((Items??[]).SelectMany(m=>(m?.Inputs??[]).Concat(m?.Outputs??[]).Concat(m?.Locals??[]))).Any(d=>d?.Structured==true);

    public VisualProject Apply(VisualProject basis)
    {
        var result = (basis with { Program = this, Blocks = Expand().Blocks }).WithSchema();
        result.Validate();
        return result;
    }

    public static TestProgram Import(VisualProject project)
    {
        if (project.Program != null) return project.Program;
        var end = project.Blocks.FirstOrDefault(b => b.Kind == BlockKind.Cleanup);
        if (end?.Disabled == true) throw new InvalidDataException("请先移除或启用禁用的收尾");
        return new(TestEnvironment.Empty,new(project.Name,[],
            [..project.Blocks.TakeWhile(b => b != end).Select(b => new ProgramStep(b))],[],
            end == null ? [] : [..project.Blocks.Where(b => b.Parent == end.Id).Select(b => b with { Parent="" })]),[]);
    }

    internal ProgramLayout Expand()
    {
        if (Environment == null || Flow == null || Items is not { Length: <=64 } ||
            Flow.Setup == null || Flow.Main == null || Flow.Cleanup == null || Flow.Fault == null ||
            string.IsNullOrWhiteSpace(Flow.Title) || Flow.Title.Length > 64)
            throw new InvalidDataException("测试程序结构无效");
        var map = new Dictionary<string,ProgramOp>();
        var blocks = new List<Block>();
        void Add(Block b, ProgramOp op)
        {
            if (blocks.Count >= 512 || !map.TryAdd(b.Id, op))
                throw new InvalidDataException("展开超过 512 步或步骤编号重复 " + b.Id);
            blocks.Add(b);
        }
        var methods = new Dictionary<string,ItemMethod>();
        foreach (var item in Items)
            if (item == null || !Formula.Identifier(item.Id) || !methods.TryAdd(item.Id,item) || item.Version < 1 ||
                string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 64 || item.Body == null ||
                item.Inputs == null || item.Outputs == null || item.Locals == null || item.Reads == null ||
                item.Writes == null || item.Cleanup == null)
                throw new InvalidDataException("测试项定义无效或编号重复");
        void Emit(ProgramStep[] steps, ProgramPhase phase)
        {
            foreach (var step in steps)
            {
                var b = step?.Node ?? throw new InvalidDataException("测试步骤缺失");
                if (step!.DeviceScope) throw new InvalidDataException("设备占用块只允许在测试项内使用。");
                if (b.Id == null || b.Id.StartsWith("p__",StringComparison.Ordinal) || b.Kind == BlockKind.Cleanup)
                    throw new InvalidDataException("保留步骤编号或非法收尾");
                if (step!.Method == "") { Add(b,new(phase,step)); continue; }
                if (step.Method == null || !methods.TryGetValue(step.Method,out var item) ||
                    b.Kind != BlockKind.Group || step.Revision != item.Version || b.Id.Length > 20 || !Formula.Identifier(b.Id))
                    throw new InvalidDataException(b.Title + " 测试项、版本或调用编号无效");
                string Id(string s) => s == "" ? "" : $"p__{b.Id.Length}_{b.Id}_{s}";
                Add(b,new(phase,step,item,step,Boundary.Enter));
                var membership = DeviceBlocks.Membership(item);
                string? scope = null;
                void ReleaseScope()
                {
                    if (scope == null) return;
                    Add(new(Id("_release"+blocks.Count),BlockKind.Note,"交还设备",b.Id),
                        new(phase,null,item,step,Boundary.Release) { Scope=scope });
                    scope = null;
                }
                foreach (var part in item.Body)
                {
                    if (part?.Node is not { } child || part.Method != "" || child.Kind is BlockKind.Cleanup or BlockKind.Parallel ||
                        child.Id == null || !Formula.Identifier(child.Id) || child.Id == "_return")
                        throw new InvalidDataException(item.Title + " 方法体步骤无效，不允许嵌套调用或并行");
                    var clone = child with { Id=Id(child.Id), Parent=child.Parent=="" ? b.Id : Id(child.Parent),
                        Input=Id(child.Input), InputB=child.InputB == null ? null : Id(child.InputB),
                        Device=step.Roles?.GetValueOrDefault(child.Device,child.Device) ?? child.Device,
                        Spec=child.Judge && step.Specification != "" ? step.Specification : child.Spec };
                    if (child.Component is { } component)
                    {
                        if(component.Inputs==null || component.Inputs.Any(c=>c?.Source==null))
                            throw new InvalidDataException("方法内工具输入无效");
                        clone = clone with { Component = component with
                        { Inputs = [..component.Inputs.Select(c => c with { Source=Id(c.Source) })] } };
                    }
                    if (child.Parent=="") ReleaseScope();
                    scope = membership.GetValueOrDefault(child.Id);
                    // Resource ownership does not introduce a variable scope. Preserve the
                    // original data dependencies across the two execution markers.
                    if (part.DeviceScope) clone = new(clone.Id,BlockKind.Note,"占用设备 · "+child.Id,b.Id);
                    else if (child.Parent==scope) clone = clone with { Parent=b.Id };
                    Add(clone,new(phase,part,item,step,part.DeviceScope?Boundary.Acquire:Boundary.None) { Scope=scope });
                }
                ReleaseScope();
                Add(new(Id("_return"),BlockKind.Note,"返回 · " + b.Title[..Math.Min(55,b.Title.Length)],b.Id),
                    new(phase,step,item,step,Boundary.Return));
            }
        }
        Add(new("p__enter",BlockKind.Note,"进入测试准备"),new(ProgramPhase.Setup,Edge:Boundary.Start));
        Emit(Flow.Setup,ProgramPhase.Setup);
        Emit(Flow.Main,ProgramPhase.Main);
        Add(new("p__done",BlockKind.Note,"主测试完成"),new(ProgramPhase.Main,Edge:Boundary.Done));
        Add(new("p__cleanup",BlockKind.Cleanup,"退出与清理"),new(ProgramPhase.Cleanup,Edge:Boundary.Exit));
        foreach (var b in Flow.Fault) Add(b with { Parent="p__cleanup" },new(ProgramPhase.Fault));
        foreach (var b in Flow.Cleanup) Add(b with { Parent="p__cleanup" },new(ProgramPhase.Cleanup));
        Add(new("p__final",BlockKind.Note,"核对工位清理","p__cleanup"),new(ProgramPhase.Cleanup,Edge:Boundary.Final));
        return new([..blocks],map);
    }

    internal void Validate(VisualProject project)
    {
        var layout = Expand();
        if (!JsonSerializer.SerializeToUtf8Bytes(layout.Blocks,VisualProject.Json).AsSpan().SequenceEqual(
                JsonSerializer.SerializeToUtf8Bytes(project.Blocks,VisualProject.Json)))
            throw new InvalidDataException("步骤与测试程序定义不一致。请在测试流程或测试项库编辑。");
        MethodLibraries.CheckBindings(project);
        ProgramRules.Check(this,project,layout);
        if (OtherFlows != null)
        {
            if (OtherFlows.Length is <1 or >15 || OtherFlows.Any(f=>f==null) ||
                OtherFlows.Append(Flow).DistinctBy(f=>f.Title).Count()!=OtherFlows.Length+1)
                throw new InvalidDataException("流程名称重复或超过 16 个入口");
            foreach (var flow in OtherFlows)
                (this with { Flow=flow, OtherFlows=null }).Apply(project with { Display=null, Template=null });
        }
    }
}

internal enum ProgramPhase { Setup, Main, Fault, Cleanup }
internal enum Boundary { None, Start, Enter, Return, Done, Exit, Final, Acquire, Release }
internal sealed record ProgramOp(ProgramPhase Phase, ProgramStep? Step=null, ItemMethod? Item=null,
    ProgramStep? Call=null, Boundary Edge=Boundary.None)
{
    internal string? Scope { get; init; }
    internal string Resolve(string key) => Call?.Variables?.GetValueOrDefault(key,key) ?? key;
}
internal sealed record ProgramLayout(Block[] Blocks, Dictionary<string,ProgramOp> Operations);
