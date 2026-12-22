using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ate.Collaboration;

// A single Studio grant backs all requests, including stateless HTTP POSTs.
internal sealed class StudioTools(Stream pipe, CancellationTokenSource lifetime, bool waitForApproval)
{
    private readonly SemaphoreSlim _serial = new(1,1);

    internal void Configure(McpServerOptions options)
    {
        options.ServerInfo = new() { Name="ate-studio", Version="1.0.0" };
        options.Capabilities = new() { Tools=new() };
        options.Handlers.ListToolsHandler = (_,ct) => new(ListTools(ct));
        options.Handlers.CallToolHandler = async (context,ct) =>
        {
            var reply = await Ask(context.Params!.Name,context.Params.Arguments,ct);
            ct.ThrowIfCancellationRequested();
            if (reply.Error == null && reply.Result.TryGetProperty("png",out var png))
                return new CallToolResult { Content=[new ImageContentBlock
                    { MimeType="image/png", Data=System.Text.Encoding.UTF8.GetBytes(png.GetString()!) }] };
            return new CallToolResult
            {
                IsError = reply.Error != null,
                StructuredContent = reply.Result,
                Content = [new TextContentBlock { Text = reply.Error!=null && !reply.Result.TryGetProperty("diagnostic",out _)
                    ? reply.Error : reply.Result.GetRawText() }]
            };
        };
    }

    private async Task<Reply> Ask(string name, object? arguments, CancellationToken token)
    {
        await _serial.WaitAsync(token);
        try
        {
            // Drain an admitted request even if one HTTP client disconnects. Abandoning a
            // partial frame would desynchronize all subsequent calls on this grant.
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            request.CancelAfter(TimeSpan.FromSeconds(15));
            await StudioLink.Send(pipe,new Request(name,JsonSerializer.SerializeToElement(arguments ?? new {})),request.Token);
            return await StudioLink.Receive<Reply>(pipe,request.Token);
        }
        catch (StudioLink.MessageTooLargeException)
        {
            // The limit is checked before the first pipe write. The client can split a batch
            // and resubmit it without losing its approved grant or pending operations.
            return new([],JsonSerializer.SerializeToElement(new {code="REQUEST_TOO_LARGE"}),"REQUEST_TOO_LARGE");
        }
        catch (Exception e) when (e is IOException or JsonException or OperationCanceledException or InvalidDataException)
        {
            lifetime.Cancel();
            return new([],JsonSerializer.SerializeToElement(new {}),"CONTEXT_CHANGED");
        }
        finally { _serial.Release(); }
    }

    private async Task<ListToolsResult> ListTools(CancellationToken token)
    {
        // Some independent clients cache only the first tools/list response. Wait on the
        // already-connected local grant, without exposing any tool before approval.
        long deadline=Environment.TickCount64+(waitForApproval ? 30_000 : 0);
        while (true)
        {
            var reply=await Ask("list",null,token);
            token.ThrowIfCancellationRequested();
            if (reply.Tools.Length>0 || reply.Error!=null || Environment.TickCount64>=deadline)
                return new ListToolsResult {Tools=reply.Tools.Select(Describe).ToList()};
            await Task.Delay(250,token);
        }
    }

    private static Tool Describe(string name)
    {
        var (description, fields) = name switch
        {
            "ate_context" => ("List approved snapshots and current rights",""),
            "ate_workflow_list" => ("List the one locally selected workflow only.","version"),
            "ate_workflow_read" => ("Read the domain vocabulary, plan instructions, required fields, source IDs, gates and revision. Original files remain external. Verify citations locally.","version"),
            "ate_workflow_guide" => ("Read predefined workflows, tools, local checkpoints and rejection paths. Optional route ID: standard, approved, revision, coverage or a domain-specific route. No execution.","version"),
            "ate_workflow_task" => ("Read review counts, unresolved requirements and current local gate.","version"),
            "ate_source_register" => ("Register external source references only. Provide a short ID, standard number or title, optional edition and optional SHA-256. Never send files, paths, links or full text. Use existing IDs for previously registered sources. Local replacement only.","version revision operation items"),
            "ate_requirement_read" or "ate_flow_read" => ("Read saved drafts, decisions and local feedback, including reviewed edits. Offset starts at 0, count 1 to 16. Use 1 if PAGE_TOO_LARGE.","version offset count"),
            "ate_coverage" => ("Trace each extracted requirement to pages, clauses and approved or pending flows. Offset starts at 0, count 1 to 16.","version offset count"),
            "ate_requirement_propose" => ("Store new or revised requirement drafts using registered source IDs, a clause or locator, exact quotes and an optional 1-based page. Use a new operation ID and current revision. Human review required.","version revision operation items"),
            "ate_flow_propose" or "ate_flow_revise" => ("Store new (propose) or replace existing unapproved (revise) flows. Use only approved requirement IDs. See ate_workflow_read. Each rule references one numeric requirement. No scripts or approvals.","version revision operation items"),
            "ate_flow_from_recipe" => ("Create pending flows from numbered domain recipes returned by ate_workflow_read. The requirement must be approved. Confirmation remains local.","version revision operation items"),
            "ate_flow_review" => ("Read per-flow local review decisions and feedback. Offset starts at 0, count 1 to 16.","version offset count"),
            "ate_flow_check" => ("Check an individual flow against its approved requirements and domain. No execution.","version flow"),
            "ate_project_generate" => ("Request a local preview of the confirmed flows. Does not open, save, apply or execute a project.","version revision operation layout"),
            "ate_catalog" => ("List supported built-in node kinds, editable parameters, limits, tree placement and stations.","version"),
            "ate_read" => ("Read an approved snapshot or a pending flow proposal by operation ID.","version"),
            "ate_check" => ("Statically validate a shared project or pending proposal without executing it.","version"),
            "ate_program_resources" => ("List resource policies, host capabilities and item IDs. Supply item for ordered steps, role mappings and device ranges. Optional proposal selects a pending candidate. No device access.","version"),
            "ate_device_blocks_propose" => ("Replace all device ranges of one unlocked item. One line per range: blockId firstStepId lastStepId. Cover all short leases with disjoint, complete top-level ranges, each including an Item device. Empty string restores whole-item ownership. Outputs turn off at handover. Local review required.","version operation item ranges"),
            "ate_test_propose" => ("Propose fixed limits (node, low, high) or ordered actions and reason when flowEdits is granted. Use basedOn to revise the current proposal with a new operation ID. See ate_catalog. Local review required.","version operation"),
            "ate_domain_propose" => ("Propose extraction of one fixed check. Local review required.","version operation node"),
            "ate_driver_propose" => ("Add a missing JavaScript method or replace one explicitly shared method. Pass expected from ate_read and a single synchronous export member, up to 4096 characters.","version operation method expected source"),
            "ate_driver_probe" => ("Request a local simulated UART probe of the proposal, fault none or late.","version operation proposal method fault timeoutMs"),
            "ate_proposal" => ("Query the status of a submitted proposal","operation"),
            "ate_simulate" => ("Request an isolated simulation of the shared snapshot","version operation station"),
            "ate_job" or "ate_cancel" => ("Query or cancel a simulation","operation"),
            "ate_data_analyze" => ("Calculate approved interval statistics using from and to, or omit both for an image-only grant.","version"),
            "ate_data_plot" => ("Plot the authorized interval in sample order.","version analysisId"),
            "ate_evidence" => ("Read up to 200 approved samples, kind events for up to 100 events, or operation for up to 40 simulation steps with original and skipped results. Offset starts at zero.","version offset count"),
            _ => throw new InvalidDataException()
        };
        var required = fields.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        string[] keys = name switch
        {
            "ate_data_analyze" => [..required,"from","to"],
            "ate_workflow_guide" => [..required,"route"],
            "ate_simulate" or "ate_read" or "ate_check" => [..required,"proposal"],
            "ate_program_resources" => [..required,"item","proposal"],
            "ate_evidence" => [..required,"kind","operation"],
            "ate_test_propose" => [..required,"node","low","high","actions","reason","basedOn"],
            _ => required
        };
        var properties = keys.ToDictionary(k => k,k => (object)new { type = k switch
        {
            "from" or "to" or "low" or "high" => "number",
            "offset" or "count" or "timeoutMs" or "revision" => "integer", _ => "string"
        }});
        if (keys.Contains("layout")) properties["layout"]=new {type="string",@enum=new[]{"Combined","Separate","ByGroup"}};
        if (keys.Contains("items")) properties["items"]=WorkflowSchema.Drafts(name);
        if (keys.Contains("ranges")) properties["ranges"]=new { type="string",maxLength=4096 };
        if (name == "ate_test_propose")
        {
            var text = new { type="string" };
            var number = new { type="number" };
            properties["actions"] = new
            {
                type="array",minItems=1,maxItems=32,
                items=new
                {
                    type="object",required=new[] { "op","node" },additionalProperties=false,
                    properties=new
                    {
                        op=new { type="string", @enum=new[] { "insert","move","remove","update" } },
                        node=text,kind=text,title=text,parent=text,after=text,input=text,inputB=text,
                        unit=text,value=number,low=number,high=number,
                        points=new { type="array",minItems=1,maxItems=128,items=number }
                    }
                }
            };
        }
        return new Tool { Name=name, Description=description, InputSchema=JsonSerializer.SerializeToElement(
            new { type="object",properties,required,additionalProperties=false }) };
    }
}
