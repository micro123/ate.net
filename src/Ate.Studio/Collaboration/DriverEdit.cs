using System.Text.Json;
using Acornima.Ast;
using Ate.Simulation;

namespace Ate.Collaboration;

// The optional source grant is limited to one synchronous member of the export
// object. Keep the surrounding module (including imports and comments) local.
internal sealed record DriverEdit(DriverDraft Draft,string Method,bool ShareMethod=false)
{
    private static ObjectExpression Table(string text)
    {
        var script = new Acornima.Parser().ParseScript(text,"driver.js",strict:true);
        var statement = script.Body.OfType<ExpressionStatement>().Select(s => s.Expression)
            .OfType<AssignmentExpression>().Single(a => a.Left is MemberExpression
            { Object:Identifier { Name:"module" },Property:Identifier { Name:"exports" }, Computed:false });
        if (statement.Operator != Acornima.Operator.Assignment || statement.Right is not ObjectExpression obj)
            throw new InvalidDataException("请使用模板的导出对象。");
        return obj;
    }

    internal string Signature => DriverDraft.Signature(Draft.Domain.Contract.Methods.Single(m => m.Name == Method));
    internal string Service
    {
        get
        {
            string description = DriverDraft.ServiceHelp(Draft.Domain);
            if (Draft.Definition == null) return description;
            var type = LineDefinition.Parse(Draft.Definition);
            var action = type.Method(Method);
            var model = Draft.Domain.Capabilities(Draft.Link);
            model?.Require(Method);
            string mapping = $"{action.Kind}    {JsonSerializer.Serialize(action.Command)}";
            if (model != null) mapping += $"    型号 {model.Id}";
            if (action.Register != null)
            {
                var r = type.Register(action.Register);
                var constraint = type.Writer(r.Name, model);
                mapping += FormattableString.Invariant($"    {r.Name}  {constraint?.Minimum ?? r.Minimum}..{constraint?.Maximum ?? r.Maximum} {r.Unit}  小数位 {r.Decimals}");
                if (r.Options != null)
                {
                    var choices = constraint == null ? r.Options : constraint.Options.ToArray();
                    mapping += "    可选 " + string.Join("、", choices.Select(o => FormattableString.Invariant($"{o.Value}={o.Title}")));
                }
                if (type.IsSlot(action))
                    mapping += $"    正弦槽 0 对应 {type.Waveform!.SineCode}，任意波槽从 1 起，首码 {type.Waveform.FirstCode}，连续编码";
                if (action.Kind == "read" && r.ReadDigits > 0) mapping += $"    回读整数位 {r.ReadDigits}";
            }
            if (action.Kind == "status") mapping += $"    关闭 {type.OffCode}  开启 {type.OnCode}";
            return description + "\n" + mapping;
        }
    }
    private Property? Locate(ObjectExpression table)
    {
        Property? match = null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in table.Properties)
        {
            if (item is not Property { Kind:PropertyKind.Init,Computed:false,Key:Identifier key } property ||
                property.Value is not (FunctionExpression { Async:false,Generator:false } or ArrowFunctionExpression { Async:false }) ||
                !names.Add(key.Name)) throw new InvalidDataException("无法唯一定位同步方法，请检查导出表。");
            if (key.Name == Method) match = property;
        }
        return match;
    }

    internal string? Original
    {
        get
        {
            if (!ShareMethod) return null;
            var property = Locate(Table(Draft.Source)) ?? throw new InvalidDataException("所选方法不存在，请用补齐入口。");
            if (property.Range.End-property.Range.Start > 4096) throw new InvalidDataException("所选方法超过 4096 字符。");
            return Draft.Source[property.Range.Start..property.Range.End];
        }
    }
    internal string Expected => Original is not { } source ? "absent" :
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source)));

    internal DriverDraft Change(string source)
    {
        if (source.Length is < 1 or > 4096 || source.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t') ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new InvalidDataException("方法过长或含有控制字符。");
        _ = Signature;
        var original = Table(Draft.Source);
        var prior = Locate(original);
        if (ShareMethod != (prior != null) || Original == source)
            throw new InvalidDataException("所选方法的授权范围或内容不匹配。");
        string wrapper = "module.exports = {";
        var single = Table(wrapper+source+"};");
        if (single.Properties.Count != 1 || single.Properties[0] is not Property { Key:Identifier id,Computed:false } member ||
            id.Name != Method || member.Range.Start != wrapper.Length || member.Range.End != wrapper.Length+source.Length)
            throw new InvalidDataException("提案必须恰好包含选定的方法。");
        string code = prior == null ? Draft.Source.Insert(original.Range.Start+1, "\n"+source+",\n") :
            Draft.Source[..prior.Range.Start]+source+Draft.Source[prior.Range.End..];
        var inserted = Locate(Table(code));
        if (inserted == null || code[inserted.Range.Start..inserted.Range.End] != source)
            throw new InvalidDataException("所选方法的语法边界不一致。");
        var next = Draft with { Source=code };
        next.Check();
        return next;
    }
}

internal sealed partial class StudioShare
{
    internal DriverEdit? Driver { get; }
    private DriverDraft? _nextDriver, _probe;
    internal string? ProbeDescription { get; private set; }

    private Reply DriverRequest(string name,JsonElement args,string operation,string body)
    {
        int fields = args.EnumerateObject().Count();
        if (args.GetProperty("method").GetString() != Driver!.Method) return Error("OUT_OF_SCOPE");
        if (name == "ate_driver_propose" && fields == 5)
        {
            if (args.GetProperty("expected").GetString() != Driver.Expected) return Error("STALE_BASE");
            if (_proposal != null) return Error("WORKSPACE_BUSY");
            string code = args.GetProperty("source").GetString()!;
            _nextDriver = Driver.Change(code);
            Description = code;
            _proposal = operation;
        }
        else if (name == "ate_driver_probe" && fields == 6 && _nextDriver != null &&
            args.GetProperty("proposal").GetString() == _proposal &&
            (_nextDriver.Domain == SimulationRuntime.Meter || _nextDriver.Definition != null))
        {
            if (JobState is "LOCAL_REVIEW_REQUIRED" or "RUNNING" or "STOPPING") return Error("WORKSPACE_BUSY");
            string? fault = args.GetProperty("fault").GetString();
            int timeout = args.GetProperty("timeoutMs").GetInt32();
            if (fault is not ("none" or "late") || timeout is < 100 or > 2000) return Error("OUT_OF_SCOPE");
            var probe = _nextDriver with { Method=Driver.Method,
                Link=_nextDriver.Link with { Transport="uart", TimeoutMs=timeout, Terminator="lf", Fault=fault },
                Input=_nextDriver.Definition == null ? 0 : _nextDriver.Input, Settings=null };
            probe.Check();
            _probe = probe;
            ProbeDescription = $"虚拟 UART    {Driver.Method}    {fault}    {timeout} ms";
            if (probe.Definition != null)
                ProbeDescription += $"    {probe.Link.Model}    {probe.Link.Baud} baud · LF    {LineDefinition.Parse(probe.Definition).Method(Driver.Method).Command}" +
                    (probe.Primitive.Input == null ? "" : $"    {probe.Input:R} {probe.Primitive.Unit}");
            _job = operation;
        }
        else return Error("INVALID_EDIT");
        _operations.Add(operation,(body,"LOCAL_REVIEW_REQUIRED"));
        _changed();
        return State(operation);
    }

    internal void DecideDriver(string id,bool accept,Action<DriverDraft> apply)
    {
        lock (_gate)
        {
            if (!Approved || _proposal != id || _nextDriver == null || JobState is "RUNNING" or "STOPPING")
                throw new InvalidOperationException("提案或探测状态已变化，请重新核对。");
            Audit(accept ? "apply-driver" : "reject-driver",id,_operations[id].Request);
            if (accept && _auditFailed) throw new IOException("无法记录协作审计。");
            if (accept) apply(_nextDriver);
            if (_job != null && JobState == "LOCAL_REVIEW_REQUIRED") Set(_job,"CANCELLED");
            _proposal = null;
            _nextDriver = null;
            Set(id,accept ? "APPLIED" : "REJECTED");
        }
    }
}
