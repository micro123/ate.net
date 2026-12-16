using System.Runtime.CompilerServices;
using System.Text.Json;
using Ate.Components;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

internal sealed class PcsFiles : IInspectionFormat
{
    internal static readonly PcsFiles Adapter = new();
    private static readonly ConditionalWeakTable<VisualProject,PcsPlan> Plans = new();

    internal static JsonElement Element<T>(T value) => JsonSerializer.SerializeToElement(value,VisualProject.Json);
    private static T Read<T>(JsonElement element)
    {
        try { return element.Deserialize<T>(VisualProject.Json) ?? throw new InvalidDataException("检测设置为空"); }
        catch (JsonException e) { throw new InvalidDataException($"检测设置字段无效 {e.Path}",e); }
    }

    internal static InspectionEvidence Evidence(PcsEvidence e,string rules) =>
        new(e.CheckId,e.Decision.ToString(),e.Observation,e.Reference,e.Inspector,e.Reviewer,e.Date,e.Scope,e.Reading,e.Unit,
            e.Attachment is { } file ? new(file.Name,file.Content,file.Hash) : null,e.ApprovedRules ?? rules);

    private static PcsEvidence Restore(InspectionEvidence e,string rules)
    {
        if (!Enum.TryParse<PcsDecision>(e.Decision,out var choice) || choice.ToString() != e.Decision)
            throw new InvalidDataException("检查结论无效 " + e.Key);
        return new(e.Key,choice,e.Observation,e.Reference,e.Inspector,e.Reviewer,e.Date,e.Scope)
        {
            ApprovedRules=e.Rules,CurrentRules=rules,
            Reading=e.Reading,Unit=e.Unit,Attachment=e.File is { } file ? new(file.Name,file.Content,file.Hash) : null
        };
    }

    private static PcsPlan Restore(JsonElement settings,InspectionCase[] conditions,InspectionReading[] readings,
        InspectionEvidence[] evidence,IEnumerable<SignalRecord> records,Func<string,string> ruleFor)
    {
        var header = Read<PcsPlan>(settings);
        if (header.Cases is not { Length:0 } || header.Evidence is not { Length:0 } || header.Measurements?.Length > 0)
            throw new InvalidDataException("检测设置不能重复包含工况或证据");
        var samples = records.ToDictionary(r => r.Row);
        var cases = conditions.Select(entry =>
        {
            var c = Read<PcsCase>(entry.Settings);
            if (c.Id != entry.Row || c.Item.ToString() != entry.Clause || c.Capture != null)
                throw new InvalidDataException(entry.Row + " 工况编号、项目或采样记录错误");
            return samples.Remove(entry.Row,out var source) ? c with { Capture=PcsTable.Capture(source,c) } : c;
        }).ToArray();
        if (samples.Count != 0) throw new InvalidDataException("采样记录未能关联到工况");
        return header with
        {
            Cases=cases,Evidence=evidence.Select(e => Restore(e,ruleFor(e.Key))).ToArray(),
            Measurements=readings.Length == 0 ? header.Measurements :
                readings.Select(r => new PcsMeasurement(r.Form,r.Location,r.Reference,r.Values)).ToArray()
        };
    }

    internal static PcsPlan Open(InspectionInput input)
    {
        var plan = Restore(input.Settings,input.Conditions,input.Readings,input.Evidence,input.Records,_ => input.Scope.Rules);
        int n = int.Parse(input.Scope.Clause);
        if (input.Scope.Basis != plan.ReviewScope(n) || !JsonElement.DeepEquals(input.Scope.Expected,Element(plan.Preset(n))))
            throw new InvalidDataException($"项目 {n} 的预期工况或复核依据与当前记录不一致");
        return plan;
    }

    internal static Dictionary<string,string> RulesByCheck(ComponentLibrary library,IEnumerable<InspectionScope> scopes)
    {
        var byClause = scopes.ToDictionary(s => s.Clause,s => s.Rules);
        var nodes = library.Nodes.ToDictionary(n => n.Key,n => n.Clause);
        return library.Catalog!.Sections.SelectMany(s => s.Checks.Select(c => (c.Key,Rules:byClause[nodes[s.Node]])))
            .ToDictionary(pair => pair.Key,pair => pair.Rules);
    }

    private static PcsPlan Decode(VisualProject project)
    {
        var set = project.Inspections!;
        var tables = project.Tables!.ToDictionary(t => t.Key);
        var rules = RulesByCheck(set.Library(project).Content,set.Scopes);
        return Restore(set.Settings,set.Conditions,set.Readings,set.Evidence,
            set.Scopes.SelectMany(s => tables[s.Table].Records),key => rules[key]);
    }

    internal static PcsPlan? Plan(VisualProject project) => project.Pcs ??
        (project.Inspections is { Package:PcsLibrary.Id } ? Plans.GetValue(project,Decode) : null);

    public void Validate(VisualProject project)
    {
        var set = project.Inspections!;
        var library = set.Library(project).Content;
        var catalog = library.Catalog!;
        if (library.Id != PcsLibrary.Id || catalog.Calculation != PcsLibrary.Calculation || catalog.Stations != 1 ||
            catalog.Sections.Length != PcsCatalog.All.Length || !catalog.Panels.Select(p => p.Key).Order()
                .SequenceEqual(PcsLibrary.Panels.Select(p => p.Key).Order()))
            throw new InvalidDataException("PCS 检测目录、计算版、页面或工位声明不兼容");
        var plan = Decode(project);
        plan.Validate();
        if (set.Serial != plan.Session.Serial) throw new InvalidDataException("检测方案序列号与试验记录不一致");
        var tables = project.Tables!.ToDictionary(t => t.Key);
        foreach (var item in PcsCatalog.All)
        {
            int number = item.Number;
            var section = catalog.Sections.SingleOrDefault(s => s.Node == PcsLibrary.Key(number));
            var node = library.Nodes.SingleOrDefault(n => n.Key == section?.Node);
            if (node == null || node.Clause != number.ToString() || node.Checklist != PcsLibrary.Manual(number) ||
                (number == 34 ? node.Conditions == null : node.Managed == null && !node.Checklist) ||
                node.Managed is { } managed && (managed.Algorithm != node.Key || managed.Version != 1 ||
                    managed.Module is not { Id:"pcs.analysis",Version:1 }) ||
                number == 34 && !LibraryFile.Encode(node.Conditions).AsSpan().SequenceEqual(
                    LibraryFile.Encode(EfficiencyLibrary.Create().Nodes[0].Conditions)) ||
                !LibraryFile.Encode(PcsLibrary.Section(item)).AsSpan().SequenceEqual(LibraryFile.Encode(section)))
                throw new InvalidDataException($"项目 {number} 的目录、方法或检查单与当前数据格式不一致");
            var scope = set.Scopes.Single(s => s.Clause == node.Clause);
            var expected = PcsTable.Build(plan,number,scope.Table);
            if (expected.BindingHash != tables[scope.Table].BindingHash || expected.Scope != scope.Basis)
                throw new InvalidDataException($"项目 {number} 的工况、点表或复核范围与记录不一致");
        }
        Plans.AddOrUpdate(project,plan);
    }

    internal static PcsCheck[] Checklist(InspectionInput input,PcsItem item) =>
        input.Section.Checks.Select(c => new PcsCheck(c.Key,item.Number,c.Prompt,input.Section.Method,input.Section.Requirement)).ToArray();

    public string[] ExpectedLabels(InspectionScope scope) =>
        Read<PcsCase[]>(scope.Expected).Select(c => $"{c.Id}  {c.Description}").ToArray();

    internal static ComponentLine[] Lines(PcsFinding[] findings) => findings.Select((f,i) =>
        new ComponentLine("r"+(i+1),f.Name,f.Unit,f.Value,f.Text,f.Rule,f.Verdict)).ToArray();

    // Checklist-only items and user rules on an otherwise declarative calculation need no installed module.
    public ComponentResult Review(InspectionInput input,TestValue rows,ComponentResult? calculated,CancellationToken token)
    {
        var plan = Open(input);
        var item = PcsCatalog.Item(int.Parse(input.Scope.Clause));
        var raw = calculated?.Lines.Select(l => new PcsFinding(l.Name,l.Rule,l.Verdict,l.Number,l.Unit,l.Text)).ToList() ?? [];
        if (plan.Cases.Length == 0)
            raw = [new($"{item.Method}  {item.Title}",$"34120 §{item.Requirement}",TestVerdict.Indeterminate,
                Text:item.Qualification(plan) ?? "缺少检测记录")];
        else if (calculated == null) raw.Add(new(item.Title,"复核工况与证据",TestVerdict.Indeterminate,
            Text:"缺少标准项目的检查证据") { Reviewable=true });
        plan.AddRules(raw,item.Number,token);
        IEnumerable<PcsFinding> ReadPoint(PcsMeasurement row)
        {
            var form = input.Section.Forms.Single(f => f.Key == row.Code);
            for (int i=0;i<form.Fields.Length;i++)
            {
                var field = form.Fields[i];
                var rule = field.Limit ?? throw new InvalidDataException("缺少表单判据 " + field.Title);
                double value = row.Values[i];
                yield return new($"{row.Location} · {form.Title} · {rule.Name}",rule.Rule,
                    value >= rule.Lower ? TestVerdict.Pass : TestVerdict.Fail,value,field.Unit);
            }
        }
        var findings = plan.Review(item,raw.ToArray(),Checklist(input,item),ReadPoint);
        var verdict = PcsFinding.Overall(findings);
        var lines = Lines(findings);
        if (calculated == null)
            return new(new Dictionary<string,TestValue> { ["result"]=InspectionResults.Encode(lines,verdict,rows) },verdict) { Lines=lines };
        var fields = new Dictionary<string,TestValue>(calculated.Values["result"].Fields)
        {
            ["verdict"]=TestValue.String(verdict.ToString())
        };
        return calculated with { Verdict=verdict,Lines=lines,Values=new Dictionary<string,TestValue> { ["result"]=TestValue.Record(fields) } };
    }
}
