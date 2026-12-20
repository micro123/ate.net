using System.Globalization;
using System.Text.RegularExpressions;
using static Ate.Workflows.WorkflowJson;

namespace Ate.Workflows;

internal static class WorkflowRules
{
    internal static void Source(WorkflowSource doc)
    {
        Key(doc.Id,"来源编号");
        Text(doc.Title,128,"标准编号或名称");
        Text(doc.Edition,64,"版本",true);
        Require(doc.Sha256 == null || doc.Sha256.Length==64 && doc.Sha256.All(char.IsAsciiHexDigit),
            "如提供原件的 SHA-256，须为 64 位十六进制");
    }

    internal static void StepShape(PlanStep step)
    {
        Key(step.Action,"动作");
        Text(step.Title,64,"步骤标题");
        foreach (var key in new[] { step.Parent,step.Input,step.InputB,step.Rule }) Key(key,"步骤引用",true);
        Text(step.Unit,32,"单位",true);
        Text(step.Note,240,"步骤说明",true,true);
        Require(new[] {step.Value,step.Low,step.High}.All(v => v == null || double.IsFinite(v.Value)) &&
            (step.Points == null || step.Points.Length is > 0 and <= 128 && step.Points.All(double.IsFinite)),"步骤数值或扫描点无效");
    }

    private static void Fields(DomainField[]? definitions, Dictionary<string,string>? fields, bool complete)
    {
        foreach (var (key,value) in fields ?? [])
        {
            var field = definitions?.SingleOrDefault(f => f.Key == key) ?? throw new InvalidDataException("未登记的领域字段 " + key);
            Text(value,240,field.Title);
            Require(field.Choices == null || field.Choices.Contains(value),field.Title + " 不在允许选项中");
        }
        if (complete)
            foreach (var field in definitions ?? [])
                Require(!field.Required || fields?.ContainsKey(field.Key) == true,"请填写 " + field.Title);
    }

    internal static void Requirement(WorkflowBook book, TestRequirement r, bool complete)
    {
        Key(r.Id);
        Text(r.Title,64,"测项标题");
        Text(r.Method,1024,"试验方法",!complete,true);
        Text(r.Conditions,1024,"条件",true,true);
        Text(r.Criterion,1024,"判据",!complete,true);
        Text(r.Missing,512,"待补资料",true,true);
        Fields(book.Template.RequirementFields,r.Fields,complete);
        Require(r.Sources.Length is >=1 and <=8 && r.Sources.All(c => c != null) && r.Sources.Distinct().Count() == r.Sources.Length,
            "每个要求需要 1 至 8 个不同的原文引用");
        foreach (var anchor in r.Sources)
        {
            Key(anchor.Source,"来源编号");
            Text(anchor.Clause,64,"条款号");
            Text(anchor.Quote,1024,"原文摘录",lines:true);
            Require(book.Sources.Any(s => s.Id == anchor.Source),"未登记的来源 " + anchor.Source);
            Require(anchor.Page == null || anchor.Page > 0,"有页码时请从 1 开始，没有页码时请省略");
        }
        if (r.Range != null)
        {
            Text(r.Range.Unit,32,"限值单位");
            Require(!r.RecordOnly && r.Range.Basis is "source" or "engineer" or "suggestion" &&
                double.IsFinite(r.Range.Low) && double.IsFinite(r.Range.High) && r.Range.Low <= r.Range.High,
                "限值或依据无效，记录型条款不能设置限值");
        }
        if (!complete) return;
        Require(string.IsNullOrWhiteSpace(r.Missing),"请先补齐缺失资料");
        Require(r.RecordOnly || r.Range != null,"没有数值判据，须补齐上下限或明确标记为仅记录");
        Require(r.Range?.Basis != "suggestion","建议的限值须先核对原文或由工程师明确给出依据");
        if (r.Range is { Basis:"source" } range)
        {
            // A direct transcription must at least show the original values and unit.
            // This does not establish their meaning. Derived tolerances need local review.
            var quotes=string.Join("\n",r.Sources.Select(s => s.Quote)).Replace('−','-');
            var numbers=Regex.Matches(quotes,@"[+-]?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?",RegexOptions.CultureInvariant)
                .Select(m => double.TryParse(m.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double n)?n:double.NaN).ToHashSet();
            Require(numbers.Contains(range.Low) && numbers.Contains(range.High) && quotes.Contains(range.Unit,StringComparison.Ordinal),
                "摘录未同时包含上下限和单位。请补全引用，或由工程师核对推导值并改为工程师补充。");
        }
    }

    internal static void Flow(WorkflowBook book, TestFlow f, bool complete)
    {
        Key(f.Id);
        Text(f.Title,64,"流程标题");
        Key(f.Group,"工程分组",true);
        Text(f.Missing,512,"待补资料",true,true);
        Fields(book.Template.FlowFields,f.Fields,complete);
        Unique(f.Requirements,1,16,id => id,"流程关联条款");
        foreach (var id in f.Requirements)
        {
            var r = book.Requirements.SingleOrDefault(r => r.Draft.Id == id);
            Require(r != null && (!complete || r.Status == ReviewStatus.Approved),"请先确认关联条款 " + id);
        }
        Unique(f.Steps,0,64,s => s.Id,"流程步骤");
        foreach (var step in f.Steps) StepShape(step);
        Require(Bytes(f).Length <= 96 * 1024,"单条流程超过 96 KiB");
        if (complete)
        {
            Require(string.IsNullOrWhiteSpace(f.Missing) && f.Steps.Length > 0,"流程缺少资料或步骤");
            WorkflowCompiler.Validate(book,f);
        }
    }

    internal static string? Problem(Action check)
    {
        try { check(); return null; }
        catch (Exception e) when (e is not OutOfMemoryException) { return e.Message; }
    }

    internal static void Validate(WorkflowBook book, bool reopening)
    {
        Require(book.Id != Guid.Empty && book.Revision is >= 1 and <= 10000,"工作流标识或修订无效");
        Text(book.Name,64,"工作流名称");
        book.Template.Check();
        Unique(book.Sources,0,16,s => s.Id,"标准来源");
        if (reopening) foreach (var doc in book.Sources) Source(doc);
        Unique(book.Requirements,0,512,r => r.Draft.Id,"测试要求");
        Unique(book.Flows,0,512,f => f.Draft.Id,"测试流程");
        Require(book.SignedGates.Distinct().Count() == book.SignedGates.Length &&
            book.SignedGates.All(k => book.Template.Gates?.Any(g => g.Id == k) == true),"审核环节无效");
        Require(book.History.Length is > 0 and <= 10000 && book.History[^1].Revision == book.Revision &&
            book.History.Length == book.Revision,"工作流记录不完整");
        if (book.Generation is { } result)
            Require(result.RequestedRevision==book.Revision-1 && Enum.IsDefined(result.Layout) &&
                result.Digests.Length is >0 and <=512 && result.Digests.All(d => d is {Length:64} && d.All(char.IsAsciiHexDigit)),
                "生成确认版本或摘要无效");
        if (!reopening) return;
        for (int i = 0; i < book.History.Length; ++i)
            Require(book.History[i] != null && book.History[i].Revision == i+1,"工作流版本不连续");
        foreach (var item in book.Requirements)
        {
            Review(item);
            Requirement(book,item.Draft,item.Status==ReviewStatus.Approved);
        }
        foreach (var item in book.Flows)
        {
            Review(item);
            Flow(book,item.Draft,item.Status==ReviewStatus.Approved);
        }
        static void Review<T>(Reviewed<T> item)
        {
            Require(item.Revision is > 0 and <= 10000 && Enum.IsDefined(item.Status),"审核状态无效");
            Text(item.Note,512,"审核意见",true,true);
            Text(item.Author,32,"来源");
        }
    }
}
