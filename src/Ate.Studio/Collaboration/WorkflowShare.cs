using System.Text.Json;
using Ate.Workflows;
using static Ate.Workflows.WorkflowJson;

namespace Ate.Collaboration;

internal sealed partial class StudioShare
{
    internal WorkflowStore? Workflow { get; }
    private WorkflowSource[]? _sources;
    private readonly bool _allowRequirements;
    private WorkflowPreview? _generation;
    private bool _localEdit;
    internal void SetWorkflowEditing(long revision,bool editing)
    {
        lock (_gate)
        {
            if (editing && Workflow?.Current.Revision!=revision)
                throw new InvalidOperationException("工作流已更新，请刷新后再编辑。");
            _localEdit=editing;
        }
    }
    // The UI renders the request and its links against a single displayed revision.
    internal (string Operation,WorkflowPreview Preview)? PendingGeneration(long shownRevision)
    {
        lock (_gate)
        {
            if (_proposal==null || _generation==null || _generation.Revision!=shownRevision ||
                Workflow?.Current.Revision!=shownRevision) return null;
            return (_proposal,_generation);
        }
    }
    internal bool AllowsRequirements => _allowRequirements;
    internal bool AllowsDrafts => _propose;
    private sealed record RecipeRequest(string Id,string Requirement,int Recipe,string Group="",Dictionary<string,string>? Fields=null,string? Title=null);
    private string[] WorkflowTools => ["ate_context","ate_workflow_list","ate_workflow_read","ate_workflow_task","ate_workflow_guide",
        "ate_requirement_read","ate_flow_read","ate_flow_review","ate_flow_check","ate_coverage",
        .._propose ? new[]{"ate_flow_propose","ate_flow_revise","ate_project_generate","ate_proposal"} : [],
        .._propose && Workflow!.Current.Template.Recipes.Length>0 ? new[]{"ate_flow_from_recipe"} : [],
        .._allowRequirements ? new[]{"ate_source_register","ate_requirement_propose"} : []];

    private static Reply WorkflowReply(object value)
    {
        var result = JsonSerializer.SerializeToElement(value,Json);
        return result.GetRawText().Length <= 240*1024 ? new([],result,null) : Error("PAGE_TOO_LARGE");
    }

    private Reply HandleWorkflow(string name,JsonElement args,WorkflowStore store)
    {
        var book = store.Current;
        if (!ReferenceEquals(_sources,book.Sources)) return Error("CONTEXT_CHANGED");
        if (_generation != null && _generation.Revision != book.Revision) DropGeneration("SUPERSEDED");
        bool Fields(params string[] keys) => args.ValueKind == JsonValueKind.Object &&
            args.EnumerateObject().Count() == keys.Length && keys.All(k => args.TryGetProperty(k,out _));
        string Get(string key) => args.GetProperty(key).GetString() ?? throw new InvalidDataException();
        int Number(string key) => args.GetProperty(key).GetInt32();
        Audit(name);
        if (_auditFailed) return Error("AUDIT_UNAVAILABLE");
        if (name=="ate_context" && Fields()) return WorkflowReply(new {version=_version,document="workflow",
            actions=Tools,expires=Expiry,development=Http?.Development==true,book.Revision,allowRequirements=_allowRequirements,
            originalFilesRead=false,allowDrafts=_propose,remainingOperations=128-_operations.Count});
        if (name=="ate_proposal" && Fields("operation"))
            return _operations.ContainsKey(Get("operation")) ? State(Get("operation")) : Error("OUT_OF_SCOPE");
        if (Get("version") != _version) return Error("STALE_BASE");
        if (name=="ate_workflow_list" && Fields("version"))
            return WorkflowReply(new {items=new[] { new {book.Id,book.Name,book.Revision} }});
        if (name=="ate_workflow_guide" && (Fields("version") || Fields("version","route")))
            return WorkflowReply(WorkflowGuide.Read(book,Tools,args.TryGetProperty("route",out _)?Get("route"):null));
        if (name=="ate_workflow_read" && Fields("version"))
        {
            var t=book.Template;
            return WorkflowReply(new {book.Id,book.Name,book.Revision,
                template=new {t.Id,t.Version,t.Title,t.Extract,t.Design,t.RequirementFields,t.FlowFields,t.Layout,t.RequireCoverage,
                    t.Gates,book.SignedGates,customRoutes=t.Routes?.Select(r => new {r.Id,r.Title}),
                    recipes=t.Recipes.Select((recipe,i) => new {recipe=i+1,recipe.Title,recipe.Steps})},
                actions=t.Catalog().Select(a => new {a.Key,a.Title,a.Role,a.Kind,unit=a.Unit!=""?a.Unit:WorkflowTemplate.FixedUnit(WorkflowTemplate.Kind(a)),
                    parameters=WorkflowTemplate.Parameters(WorkflowTemplate.Kind(a))}),
                sources=book.Sources,sourceVerification="external-manual",originalFilesRead=false,
                requirements=book.Requirements.Length,flows=book.Flows.Length,
                rules="Read authorized originals outside Studio. Register only source references. Supply verbatim quotations with clause or locator and optional 1-based page. The engineer verifies them against originals. Reference approved requirement IDs in Check.rule. Local decisions only."});
        }
        if (name=="ate_workflow_task" && Fields("version"))
        {
            var next = _localEdit ? new WorkflowNext("edit","LOCAL_EDIT_IN_PROGRESS") : WorkflowGuide.Next(book,Tools,_proposal);
            var gate = (book.Template.Gates??[]).FirstOrDefault(g=>g.Id==next.Gate);
            var covered = book.Flows.Where(f => f.Status==ReviewStatus.Approved).SelectMany(f => f.Draft.Requirements).ToHashSet();
            return WorkflowReply(new {book.Revision,gate,request=_proposal,book.Generation,next,
                requirements=book.Requirements.GroupBy(r => r.Status)
                .ToDictionary(g => g.Key.ToString(),g => g.Count()),flows=book.Flows.GroupBy(f => f.Status).ToDictionary(g => g.Key.ToString(),g => g.Count()),
                uncovered=book.Requirements.Where(r => r.Status==ReviewStatus.Approved && !covered.Contains(r.Draft.Id)).Select(r => r.Draft.Id),
                needsLocalReview=next.State is "LOCAL_REVIEW_REQUIRED" or "LOCAL_EDIT_IN_PROGRESS"});
        }
        if (name is "ate_requirement_read" or "ate_flow_read" or "ate_flow_review" or "ate_coverage" && Fields("version","offset","count"))
        {
            int start=Number("offset"),count=Number("count");
            if (start<0 || count is <1 or >16) return Error("OUT_OF_SCOPE");
            Reply Page<T>(IEnumerable<T> items,int total) => start > total ? Error("OUT_OF_SCOPE") :
                WorkflowReply(new {book.Revision,total,offset=start,more=start+count<total,items=items.Skip(start).Take(count)});
            return name switch
            {
                "ate_requirement_read" => Page(book.Requirements,book.Requirements.Length),
                "ate_flow_read" => Page(book.Flows,book.Flows.Length),
                "ate_flow_review" => Page(book.Flows.Select(f => new {f.Draft.Id,f.Draft.Title,f.Revision,f.Status,f.Note}),book.Flows.Length),
                _ => Page(book.Requirements.Select(r => WorkflowCompiler.Coverage(book,r)),book.Requirements.Length)
            };
        }
        if (name=="ate_flow_check" && Fields("version","flow"))
        {
            var flow=book.Flows.SingleOrDefault(f => f.Draft.Id==Get("flow"));
            if (flow == null) return Error("OUT_OF_SCOPE");
            string? diagnostic=WorkflowRules.Problem(() => WorkflowRules.Flow(book,flow.Draft,true));
            return WorkflowReply(new {book.Revision,flow.Status,valid=diagnostic==null,diagnostic,executed=false});
        }
        if (!_propose || name is not ("ate_flow_propose" or "ate_flow_revise" or "ate_flow_from_recipe" or "ate_source_register" or "ate_requirement_propose" or "ate_project_generate"))
            return Error("OUT_OF_SCOPE");
        bool generate = name=="ate_project_generate";
        if (!Fields("version","revision","operation",generate ? "layout" : "items")) return Error("INVALID_EDIT");
        string operation=Get("operation");
        if (operation.Length is <1 or >64 || !operation.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            return Error("INVALID_EDIT");
        string body=name+"/"+RequestDigest(args);
        if (_operations.TryGetValue(operation,out var prior)) return prior.Request == body ? State(operation) : Error("OPERATION_CONFLICT");
        if (_localEdit) return Error("LOCAL_EDIT_IN_PROGRESS");
        if (_operations.Count >= 128) return Error("CAPACITY");
        if (args.GetProperty("revision").GetInt64()!=book.Revision) return Error("STALE_BASE");
        Audit("workflow-proposal",operation,body);
        if (_auditFailed) return Error("AUDIT_UNAVAILABLE");
        try
        {
            if (generate)
            {
                if (_generation != null) return Error("WORKSPACE_BUSY");
                var layout = args.GetProperty("layout").Deserialize<ProjectLayout>(Json);
                _generation=store.AtRevision(book.Revision,b => WorkflowCompiler.Generate(b,layout));
                _proposal=operation;
            }
            else
            {
                var items=args.GetProperty("items");
                if (name=="ate_source_register")
                {
                    var references = items.Deserialize<WorkflowSource[]>(Json) ?? throw new InvalidDataException();
                    _sources=store.Register(book.Revision,references,"mcp").Sources;
                }
                else if (name=="ate_requirement_propose")
                {
                    var requirements = items.Deserialize<TestRequirement[]>(Json) ?? throw new InvalidDataException();
                    store.Propose(book.Revision,requirements,"mcp");
                }
                else
                {
                    TestFlow WithRecipe(RecipeRequest request)
                    {
                        var requirement=book.Requirements.SingleOrDefault(r => r.Draft.Id==request.Requirement);
                        if (requirement?.Status!=ReviewStatus.Approved || request.Recipe<1 || request.Recipe>book.Template.Recipes.Length)
                            throw new InvalidDataException("请指定已确认条款和存在的配方");
                        return book.Template.Instantiate(request.Recipe-1,requirement.Draft,request.Id) with
                            {Group=request.Group,Fields=request.Fields,Title=request.Title ?? requirement.Draft.Title};
                    }
                    var flows = name=="ate_flow_from_recipe"
                        ? items.Deserialize<RecipeRequest[]>(Json)?.Select(WithRecipe).ToArray() ?? throw new InvalidDataException()
                        : items.Deserialize<TestFlow[]>(Json) ?? throw new InvalidDataException();
                    if (flows.Any(f => f == null || book.Flows.Any(old => old.Draft.Id==f.Id) != (name=="ate_flow_revise")))
                        return Error("USE_MATCHING_FLOW_OPERATION");
                    store.Propose(book.Revision,flows,"mcp");
                }
                if (_generation != null) DropGeneration("SUPERSEDED");
            }
            _operations.Add(operation,(body,generate ? "LOCAL_REVIEW_REQUIRED" : name=="ate_source_register" ? "SOURCES_REGISTERED" : "DRAFT_STORED"));
            _changed();
            return State(operation);
        }
        catch (InvalidOperationException) { return Error("STALE_BASE"); }
        catch (InvalidDataException e)
        {
            return new([],JsonSerializer.SerializeToElement(new {code="INVALID_DRAFT",diagnostic=e.Message}),"INVALID_DRAFT");
        }
        catch (IOException) { return Error("STORAGE_UNAVAILABLE"); }
    }

    private void DropGeneration(string state)
    {
        if (_proposal is not { } op) return;
        _generation=null;
        _proposal=null;
        Set(op,state);
    }

    // Local consent releases the preview for inspection in Studio. Export and opening an
    // editor are separate local actions, never an MCP capability.
    internal WorkflowPreview? DecideGeneration(string id,bool accept)
    {
        lock (_gate)
        {
            if (!Approved || _proposal != id || _generation is not { } preview || Workflow == null)
                throw new InvalidOperationException("生成请求已变化");
            if (preview.Revision!=Workflow.Current.Revision)
            {
                DropGeneration("SUPERSEDED");
                throw new InvalidOperationException("生成预览已失效，请刷新最新版本");
            }
            Audit(accept?"accept-generation":"reject-generation",id);
            if (accept && _auditFailed) throw new IOException("无法记录本次操作");
            var reviewed=Workflow.ReviewGeneration(preview,accept);
            DropGeneration(accept ? "PREVIEW_ACCEPTED" : "REJECTED");
            return reviewed;
        }
    }
}
