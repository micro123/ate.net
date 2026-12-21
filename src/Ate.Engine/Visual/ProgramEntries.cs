namespace Ate.Visual;

public static class ProgramEntries
{
    public static TestProgram DuplicateEntry(this TestProgram p, string title) => p with
    {
        Flow=p.Flow with { Title=title },
        OtherFlows=[..p.OtherFlows??[],p.Flow]
    };

    public static TestProgram SelectEntry(this TestProgram p,string title)
    {
        if (title==p.Flow.Title) return p;
        var next=p.OtherFlows?.SingleOrDefault(f=>f.Title==title) ?? throw new InvalidDataException("未知流程 "+title);
        return p with { Flow=next, OtherFlows=[..p.OtherFlows!.Select(f=>f==next?p.Flow:f)] };
    }

    // Flatten a bounded, non-recursive group of calls. The resulting IDs stay stable in debug and evidence.
    public static ProgramStep[] Series(this ItemMethod method,string id,string title,IEnumerable<Dictionary<string,string>> arguments)
    {
        var rows=arguments.Take(65).ToArray();
        if (rows.Length is <1 or >64 || rows.Any(row=>row==null))
            throw new InvalidDataException("请选择 1 至 64 组参数");
        return [new(new(id,BlockKind.Group,title)),..rows.Select((row,i)=>
            new ProgramStep(new(id+"_"+(i+1),BlockKind.Group,method.Title,id),
                Method:method.Id,Arguments:new(row),Revision:method.Version))];
    }
}
