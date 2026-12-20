using System.Text.Json;
using static Ate.Workflows.WorkflowJson;

namespace Ate.Workflows;

// All local decisions and MCP edits use the same revision check. A failed mutation
// publishes neither a new in-memory version nor a partially saved file.
internal sealed class WorkflowStore
{
    private sealed record Saved(string Format, string Digest, WorkflowBook Book);
    private const string Format = "ATE.NET/Workflow/1";
    private const int MaxBytes = 48 << 20;
    private readonly Lock _gate = new();
    private readonly string _file;
    private WorkflowBook _book;
    private string _stamp = "";
    internal WorkflowBook Current { get { lock (_gate) return _book; } }
    private WorkflowStore(string file, WorkflowBook book) { _file=file; _book=book; }

    internal static IEnumerable<Guid> List(string root)
    {
        var directory = Path.Combine(root,"workflows");
        return !Directory.Exists(directory) ? [] : Directory.EnumerateFiles(directory,"*.ateflow")
            .Where(p => Guid.TryParseExact(Path.GetFileNameWithoutExtension(p),"N",out _))
            .OrderByDescending(File.GetLastWriteTimeUtc).Select(p => Guid.ParseExact(Path.GetFileNameWithoutExtension(p),"N"));
    }

    private static string FileName(string root,Guid id) => Path.Combine(root,"workflows",id.ToString("N") + ".ateflow");

    // A label for the local picker, never authoritative. Full integrity and shape checks run on open.
    internal static string Label(string root,Guid id)
    {
        try
        {
            using var file=File.OpenRead(FileName(root,id));
            Span<byte> buffer=stackalloc byte[4096];
            var reader=new Utf8JsonReader(buffer[..file.ReadAtLeast(buffer,buffer.Length,false)],false,default);
            while (reader.Read())
                if (reader.CurrentDepth==2 && reader.TokenType==JsonTokenType.PropertyName && reader.ValueTextEquals("name") && reader.Read())
                {
                    string? name=reader.GetString();
                    Text(name,64,"工作流名称");
                    return name+"    ·    "+File.GetLastWriteTime(file.Name).ToString("yyyy-MM-dd HH:mm");
                }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return id.ToString("N")+"    ·    待核对";
    }

    internal static WorkflowStore Open(string root,Guid id)
    {
        var file = FileName(root,id);
        var bytes = RunPackage.ReadSnapshot(file,MaxBytes,default);
        var saved = From<Saved>(bytes);
        Require(saved.Format == Format && saved.Book.Id == id && Digest(saved.Book) == saved.Digest,"工作流文件或内容摘要不匹配");
        WorkflowRules.Validate(saved.Book,true);
        return new(file,saved.Book) { _stamp=Hash(bytes) };
    }

    internal static WorkflowStore Create(string root,string name,WorkflowTemplate template,params WorkflowSource[] sources)
    {
        template.Check();
        Unique(sources,0,16,s => s.Id,"标准来源");
        foreach (var source in sources) WorkflowRules.Source(source);
        var book = new WorkflowBook(Guid.NewGuid(),name,0,template,sources,[],[],[],[]);
        var store = new WorkflowStore(FileName(root,book.Id),book);
        store.Save(book,"local","create",template.Id,new {template,sources},"");
        return store;
    }

    private void CheckDisk()
    {
        if (_stamp != "" && (!File.Exists(_file) || Hash(RunPackage.ReadSnapshot(_file,MaxBytes,default)) != _stamp))
            throw new InvalidOperationException("工作流已在另一窗口修改，请重新打开。");
    }

    internal T AtRevision<T>(long revision, Func<WorkflowBook,T> read)
    {
        lock (_gate)
        {
            RequireRevision(revision);
            CheckDisk();
            return read(_book);
        }
    }

    private void RequireRevision(long revision)
    {
        if (revision != _book.Revision) throw new InvalidOperationException("工作流已更新，请刷新后再审阅。");
    }

    private WorkflowBook Save(WorkflowBook next,string actor,string action,string item,object detail,string note)
    {
        Text(note,512,"审核意见",true,true);
        long revision = _book.Revision+1;
        var entry = new WorkflowEvent(revision,DateTimeOffset.UtcNow,actor,action,item,Digest(detail),note);
        next = next with { Revision=revision, History=[.._book.History,entry],
            Generation=next.Generation?.RequestedRevision==_book.Revision ? next.Generation : null };
        WorkflowRules.Validate(next,false);
        var bytes = Bytes(new Saved(Format,Digest(next),next));
        Require(bytes.Length <= MaxBytes,"当前工作流过大，请拆分为多个工作流");
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        using var scope = new FileStream(_file + ".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
        CheckDisk();
        string temp = _file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            File.Move(temp,_file,_stamp != "");
        }
        finally { File.Delete(temp); }
        _stamp = Hash(bytes);
        return _book = next;
    }

    private static int Order(string before) => before switch
    {
        "extract" => 1, "design" => 2, "generate" => 3, _ => throw new InvalidDataException("未知阶段")
    };

    internal WorkflowPreview? ReviewGeneration(WorkflowPreview preview,bool accept)
    {
        lock (_gate)
        {
            RequireRevision(preview.Revision);
            Require(preview.Id==_book.Id,"生成预览不属于本工作流");
            var decision=new GenerationReview(preview.Revision,preview.Layout,accept,
                preview.Outputs.Select(o => o.Project.Digest()).ToArray());
            var next=Save(_book with {Generation=decision},"local",accept?"accept-preview":"reject-preview",
                preview.Layout.ToString(),decision,"");
            return accept ? preview with {Revision=next.Revision} : null;
        }
    }

    internal static WorkflowPreview? ResumePreview(WorkflowBook book)
    {
        if (book.Generation is not {Accepted:true} receipt) return null;
        var preview=WorkflowCompiler.Generate(book,receipt.Layout);
        Require(preview.Outputs.Select(o => o.Project.Digest()).SequenceEqual(receipt.Digests),
            "生成器或工程内容已变更，请重新检查并生成预览");
        return preview;
    }
    private static WorkflowBook ResetGates(WorkflowBook book,string from) => book with
    {
        SignedGates=(book.Template.Gates ?? []).Where(g => Order(g.Before)<Order(from) &&
            book.SignedGates.Contains(g.Id)).Select(g => g.Id).ToArray()
    };
    internal static ReviewGate? NextGate(WorkflowBook book,string before) =>
        (book.Template.Gates ?? []).OrderBy(g => Order(g.Before)).FirstOrDefault(g =>
            Order(g.Before) <= Order(before) && !book.SignedGates.Contains(g.Id));
    internal static void RequireGates(WorkflowBook book,string before)
    {
        if (NextGate(book,before) is { } gate) throw new InvalidDataException("等待本机审核 · " + gate.Title);
    }
    internal WorkflowBook SignGate(long revision,string gateId,string note)
    {
        lock (_gate)
        {
            RequireRevision(revision);
            var gate = NextGate(_book,"generate");
            Require(gate != null && gate.Id == gateId && !string.IsNullOrWhiteSpace(note),"请按顺序复核，填写本机审核意见");
            if (gate!.Before == "extract") Require(_book.Sources.Length>0,"请先登记标准来源");
            if (gate.Before == "design") Require(_book.Requirements.Any(r => r.Status == ReviewStatus.Approved),"请先确认条款");
            if (gate.Before == "generate") Require(_book.Flows.Any(f => f.Status == ReviewStatus.Approved),"请先确认流程");
            return Save(_book with { SignedGates=[.._book.SignedGates,gateId] },"local","sign",gateId,gate,note);
        }
    }

    private static WorkflowBook Invalidate(WorkflowBook book,HashSet<string> changed)
    {
        return ResetGates(book,"design") with
        {
            Flows=book.Flows.Select(f => f.Status != ReviewStatus.Rejected && f.Draft.Requirements.Any(changed.Contains)
                ? f with { Revision=f.Revision+1, Status=ReviewStatus.Outdated } : f).ToArray()
        };
    }

    // Registration is append-only for MCP. Replacing even a single source is a
    // separate local decision. Without the original we cannot compare individual pages.
    internal WorkflowBook Register(long revision,WorkflowSource[] items,string actor)
    {
        lock (_gate)
        {
            RequireRevision(revision);
            Unique(items,1,16,s => s.Id,"本次登记的来源");
            foreach (var source in items) WorkflowRules.Source(source);
            var next = _book with { Sources=[.._book.Sources,..items] };
            return Save(ResetGates(next,"extract"),actor,"register-sources",
                string.Join(",",items.Select(s => s.Id)),items,"");
        }
    }

    internal WorkflowBook ReplaceSource(long revision,WorkflowSource source)
    {
        lock (_gate)
        {
            RequireRevision(revision);
            WorkflowRules.Source(source);
            var previous=_book.Sources.Single(s => s.Id==source.Id);
            Require(previous!=source,"来源信息没有变化");
            var affected=_book.Requirements.Where(r => r.Status!=ReviewStatus.Rejected &&
                r.Draft.Sources.Any(s => s.Source==source.Id)).Select(r => r.Draft.Id).ToHashSet();
            var next = _book with
            {
                Sources=_book.Sources.Select(s => s.Id==source.Id?source:s).ToArray(),
                Requirements=_book.Requirements.Select(r => affected.Contains(r.Draft.Id)
                    ? r with { Revision=r.Revision+1, Status=ReviewStatus.Outdated } : r).ToArray()
            };
            return Save(ResetGates(Invalidate(next,affected),"extract"),"local","replace-source",
                source.Id,new {previous,source},$"涉及 {affected.Count} 条要求，需核对新版本后重新提交");
        }
    }

    private static Reviewed<T> Draft<T>(T item,Reviewed<T>? previous,string actor)
    {
        Require(actor != "mcp" || previous?.Status != ReviewStatus.Approved,"已确认的内容只能由本机重新打开");
        return new(item,(previous?.Revision ?? 0)+1,actor,Note:previous?.Note ?? "");
    }

    internal WorkflowBook Propose(long revision,TestRequirement[] items,string actor)
    {
        lock (_gate)
        {
            RequireRevision(revision);
            RequireGates(_book,"extract");
            Unique(items,1,actor=="mcp" ? 16 : 512,i => i.Id,"提议条款");
            var entries = _book.Requirements.ToList();
            foreach (var item in items)
            {
                WorkflowRules.Requirement(_book,item,false);
                Require(actor != "mcp" || item.Range?.Basis != "engineer","MCP 不能声明工程师提供的限值");
                int i = entries.FindIndex(r => r.Draft.Id == item.Id);
                var draft = Draft(item,i < 0 ? null : entries[i],actor);
                if (i < 0) entries.Add(draft); else entries[i]=draft;
            }
            var next = Invalidate(_book with { Requirements=[..entries] },items.Select(i => i.Id).ToHashSet());
            return Save(next,actor,"requirements",string.Join(",",items.Select(i => i.Id)),items,"");
        }
    }

    internal WorkflowBook Propose(long revision,TestFlow[] items,string actor)
    {
        lock (_gate)
        {
            RequireRevision(revision);
            RequireGates(_book,"design");
            Unique(items,1,16,f => f.Id,"提议流程");
            var entries = _book.Flows.ToList();
            foreach (var item in items)
            {
                WorkflowRules.Flow(_book,item,false);
                Require(item.Requirements.All(id => _book.Requirements.Any(r => r.Draft.Id == id &&
                    r.Status == ReviewStatus.Approved)),"仅能根据已确认的要求设计流程");
                int i = entries.FindIndex(f => f.Draft.Id == item.Id);
                var draft = Draft(item,i < 0 ? null : entries[i],actor);
                if (i < 0) entries.Add(draft); else entries[i]=draft;
            }
            return Save(ResetGates(_book,"generate") with { Flows=[..entries] },actor,"flows",
                string.Join(",",items.Select(i => i.Id)),items,"");
        }
    }

    internal WorkflowBook Decide(long revision,bool flow,string id,ReviewStatus decision,string note)
    {
        lock (_gate)
        {
            RequireRevision(revision);
            Require(decision is ReviewStatus.Approved or ReviewStatus.Rejected or ReviewStatus.Pending,"无效审核结果");
            Require(decision != ReviewStatus.Rejected || !string.IsNullOrWhiteSpace(note),"请填写拒绝原因");
            bool approve = decision == ReviewStatus.Approved;
            if (approve) RequireGates(_book,flow ? "design" : "extract");
            Reviewed<T> Review<T>(Reviewed<T> item)
            {
                Require(item.Status != decision,"该项已处理");
                Require(decision == ReviewStatus.Pending || item.Status is ReviewStatus.Pending or ReviewStatus.Outdated,
                    "请先重新打开该项");
                return item with { Status=decision, Note=note, Revision=item.Revision+1 };
            }
            if (flow)
            {
                var previous = _book.Flows.Single(f => f.Draft.Id == id);
                if (approve) WorkflowRules.Flow(_book,previous.Draft,true);
                var updated = Review(previous);
                var next = ResetGates(_book,"generate") with { Flows=_book.Flows.Select(f => f == previous ? updated : f).ToArray() };
                return Save(next,"local","flow-"+decision,id,updated,note);
            }
            else
            {
                var previous = _book.Requirements.Single(r => r.Draft.Id == id);
                Require(previous.Status!=ReviewStatus.Outdated || decision==ReviewStatus.Rejected,
                    "来源已更新，请对照原件编辑并重新提交条款");
                WorkflowRules.Requirement(_book,previous.Draft,approve);
                var updated = Review(previous);
                var next = _book with { Requirements=_book.Requirements.Select(r => r == previous ? updated : r).ToArray() };
                return Save(Invalidate(next,[id]),"local","requirement-"+decision,id,updated,note);
            }
        }
    }
}
