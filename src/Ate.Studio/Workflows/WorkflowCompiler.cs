using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Ate.Visual;
using static Ate.Workflows.WorkflowJson;

namespace Ate.Workflows;

internal sealed record FlowMapping(string Id, int Revision, string GroupNode, string[] Requirements,
    Dictionary<string,string> Nodes, Dictionary<string,string> Judgments);
internal sealed record WorkflowOutput(VisualProject Project, FlowMapping[] Mapping);
internal sealed record WorkflowPreview(Guid Id, long Revision, ProjectLayout Layout, WorkflowOutput[] Outputs);

internal static class WorkflowCompiler
{
    // Include the flow ID length to make e.g. a_b/c and a/b_c distinct. Step IDs are
    // stable across splitting, regrouping, ordering and unrelated document updates.
    private static string Node(string flow,string id) => $"w{flow.Length}_{flow}_{id}";

    private static void Append(WorkflowBook book, TestFlow flow, List<Block> blocks)
    {
        string group = "g_" + flow.Id;
        blocks.Add(new(group,BlockKind.Group,flow.Title));
        var actions = book.Template.Catalog().ToDictionary(a => a.Key);
        var requirements = flow.Requirements.ToDictionary(id => id,
            id => book.Requirements.Single(r => r.Draft.Id == id).Draft);
        var rules = new HashSet<string>();
        var seen = new HashSet<string>();
        var records = new HashSet<string>();
        foreach (var step in flow.Steps)
        {
            if (!actions.TryGetValue(step.Action,out var action))
                throw new InvalidDataException($"步骤 {step.Id} 缺少领域动作 {step.Action}");
            var kind = WorkflowTemplate.Kind(action);
            var parameters = WorkflowTemplate.Parameters(kind);
            bool Has(string key) => key switch
            {
                "value" => step.Value != null, "input" => step.Input != "", "inputB" => step.InputB != "",
                "points" => step.Points != null, "low" => step.Low != null, "high" => step.High != null,
                "rule" => step.Rule != "", "unit" => step.Unit != "" || action.Unit != "", _ => false
            };
            void Check(bool ok,string message) => Require(ok,$"步骤 {step.Id} · {message}");
            foreach (var key in new[] { "value","input","inputB","points","low","high","rule" })
                Check(!Has(key) || parameters.Contains(key) || parameters.Contains(key+"?"),"不支持参数 " + key);
            if (kind is BlockKind.Supply or BlockKind.Load)
                Check(Has("value") != Has("input"),"设定值与输入变量必须二选一");
            else foreach (var key in parameters) Check(key.EndsWith('?') || Has(key),"缺少 " + key);
            foreach (var id in new[] { step.Parent,step.Input,step.InputB })
                Check(id == "" || seen.Contains(id),"找不到本流程的上游步骤 " + id);
            string unit = WorkflowTemplate.FixedUnit(kind);
            if (unit == "") unit = action.Unit;
            if (unit == "" && parameters.Contains("unit")) unit = step.Unit;
            var low = step.Low ?? 0;
            var high = step.High ?? 0;
            if (step.Rule != "" && kind == BlockKind.Report)
            {
                Check(requirements.TryGetValue(step.Rule,out var record) && record.RecordOnly,"记录步骤只能绑定仅记录要求");
                records.Add(step.Rule);
            }
            else if (step.Rule != "")
            {
                if (!requirements.TryGetValue(step.Rule,out var req) || req.Range is not { } range)
                    throw new InvalidDataException($"步骤 {step.Id} 没有关联可用的数值判据");
                Check(unit == "" || unit == range.Unit,"动作与判据单位不一致");
                (low,high,unit) = (range.Low,range.High,range.Unit);
                rules.Add(step.Rule);
            }
            string Ref(string id) => id == "" ? "" : Node(flow.Id,id);
            var block = new Block(Ref(step.Id),kind,step.Title,step.Parent == "" ? group : Ref(step.Parent),
                Ref(step.Input),step.Value ?? 0,low,high,unit,step.Points == null ? "" :
                string.Join(',',step.Points.Select(p => p.ToString("R",CultureInfo.InvariantCulture))));
            block = ScalarMath.Connect(block,block.Input,step.InputB == "" ? null : Ref(step.InputB),blocks);
            Check(step.Unit == "" || step.Unit == block.Unit,"单位与动作或连线不一致");
            blocks.Add(block);
            seen.Add(step.Id);
        }
        foreach (var r in requirements.Values)
            Require(r.RecordOnly ? records.Contains(r.Id) : rules.Contains(r.Id),
                r.Id + (r.RecordOnly ? " 需要通过 rule 绑定记录步骤" : " 缺少对应的判定步骤"));
    }

    internal static void Validate(WorkflowBook book,TestFlow flow)
    {
        var blocks = new List<Block>();
        Append(book,flow,blocks);
        VisualRun.Check(new VisualProject("Check",[ ..blocks ]));
    }

    internal static WorkflowPreview Generate(WorkflowBook book, ProjectLayout layout)
    {
        WorkflowStore.RequireGates(book,"generate");
        Require(Enum.IsDefined(layout),"不支持的工程布局");
        var approved = book.Flows.Where(f => f.Status == ReviewStatus.Approved).ToArray();
        Require(approved.Length > 0,"尚无已确认流程");
        if (book.Template.RequireCoverage)
            Require(book.Requirements.All(r => r.Status == ReviewStatus.Rejected ||
                r.Status == ReviewStatus.Approved && approved.Any(f => f.Draft.Requirements.Contains(r.Draft.Id))) &&
                book.Flows.All(f => f.Status is ReviewStatus.Approved or ReviewStatus.Rejected),"此模板要求处理全部待审项并覆盖每条已确认要求");
        if (layout == ProjectLayout.ByGroup)
            Require(approved.All(f => f.Draft.Group != ""),"按组生成时，每条已确认流程都要有工程分组");
        var groups = approved.GroupBy(f => layout switch
        {
            ProjectLayout.Combined => "all", ProjectLayout.ByGroup => f.Draft.Group, _ => f.Draft.Id
        }).ToArray();
        Require(groups.DistinctBy(g => g.Key,StringComparer.OrdinalIgnoreCase).Count() == groups.Length,"工程分组不能仅大小写不同");
        var outputs = new List<WorkflowOutput>();
        string prefix = new(book.Name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(20).ToArray());
        foreach (var group in groups)
        {
            var blocks = new List<Block>();
            var mappings = new List<FlowMapping>();
            foreach (var item in group)
            {
                var f = item.Draft;
                WorkflowRules.Flow(book,f,false);
                Require(string.IsNullOrWhiteSpace(f.Missing) && f.Requirements.All(id => book.Requirements.Any(r =>
                    r.Draft.Id == id && r.Status == ReviewStatus.Approved)),"流程仍缺资料或关联了未确认条款");
                Append(book,f,blocks);
                mappings.Add(new(f.Id,item.Revision,"g_" + f.Id,f.Requirements,
                    f.Steps.ToDictionary(s => s.Id,s => Node(f.Id,s.Id)),
                    f.Steps.Where(s => s.Rule != "").ToDictionary(s => Node(f.Id,s.Id),s => s.Rule)));
            }
            var project = new VisualProject($"WF_{prefix}_{group.Key}",[..blocks]);
            VisualRun.Check(project);
            Require(project.Bytes().Length <= project.MaximumBytes,"目标工程过大，请按组拆分");
            outputs.Add(new(project,[..mappings]));
        }
        return new(book.Id,book.Revision,layout,[..outputs]);
    }

    internal static object Coverage(WorkflowBook book, Reviewed<TestRequirement> r)
    {
        var related = book.Flows.Where(f => f.Draft.Requirements.Contains(r.Draft.Id)).ToArray();
        return new { r.Draft.Id,r.Draft.Title,r.Status,r.Revision,
            r.Draft.RecordOnly,r.Draft.Range,
            sources = r.Draft.Sources.Select(s => new { s.Source,s.Page,s.Clause }),
            covered = r.Status == ReviewStatus.Approved && related.Any(f => f.Status == ReviewStatus.Approved),
            flows = related.Select(f => new { f.Draft.Id,f.Status }) };
    }

    // One explicit local export. The map is separate from the executable format, contains
    // no document text or private comments and names the exact project digest it describes.
    internal static void Export(WorkflowBook book, WorkflowPreview preview, string path)
    {
        Require(preview.Id == book.Id && preview.Revision == book.Revision,"预览已过期");
        Require(path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase),"请指定新的 .zip 文件");
        var temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var file = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using (var zip = new ZipArchive(file,ZipArchiveMode.Create))
            {
                foreach (var output in preview.Outputs)
                {
                    using var entry = zip.CreateEntry(output.Project.Name+".atevis").Open();
                    entry.Write(output.Project.Bytes());
                }
                using var map = zip.CreateEntry("trace.json").Open();
                JsonSerializer.Serialize(map,new
                {
                    format="ATE.NET/WorkflowTrace/1",book.Id,book.Revision,preview.Layout,
                    template=new {book.Template.Id,book.Template.Version,digest=Digest(book.Template)},
                    sources=book.Sources,sourceVerification="external-manual",originalFilesRead=false,
                    coverage=book.Requirements.Select(r => Coverage(book,r)),
                    projects=preview.Outputs.Select(o => new {o.Project.Name,digest=o.Project.Digest(),o.Mapping})
                },Pretty);
            }
            File.Move(temp,path,false);
        }
        finally { File.Delete(temp); }
    }
}
