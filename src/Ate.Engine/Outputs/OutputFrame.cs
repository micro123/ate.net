namespace Ate.Outputs;

// Immutable index for one batch. One page refresh resolves every binding against the same index.
public sealed class OutputFrame
{
    private readonly Dictionary<(string Station, string Instance, string Output), OutputSnapshot[]> _calls;
    private readonly HashSet<(string Station,string Instance)> _active;
    public Guid Batch { get; }
    public IReadOnlyList<OutputSnapshot> Snapshots { get; }
    public bool Historical { get; }

    public OutputFrame(Guid batch, IEnumerable<OutputSnapshot> snapshots,
        IEnumerable<(string Station,string Instance)>? active = null, bool historical = false)
    {
        Batch = batch;
        Historical = historical;
        var all = snapshots.ToArray();
        if (all.Any(s => s.Identity.Batch != batch || s.Identity.Revision < 0) ||
            all.GroupBy(s => s.Identity.Station).Any(g => g.Select(s => s.Identity.Run).Distinct().Count() != 1))
            throw new InvalidDataException("不能混用批次或同工位的不同运行");
        Snapshots = Array.AsReadOnly(all);
        _active = (active ?? []).ToHashSet();
        _calls = all.GroupBy(s => (s.Identity.Station,s.Identity.Instance,s.Identity.Output))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.Identity.Revision).ToArray());
        foreach (var group in _calls.Values)
            if (group.DistinctBy(c => c.Identity.Revision).Count() != group.Length)
                throw new InvalidDataException("同一来源快照修订号重复");
    }

    public bool Previous(OutputIdentity identity) => _active.Contains((identity.Station,identity.Instance));
    public IReadOnlyList<OutputSnapshot> Calls(OutputAddress source, string current) =>
        Array.AsReadOnly(_calls.GetValueOrDefault((source.At(current),source.Instance,source.Output)) ?? []);

    public OutputSnapshot? Find(OutputAddress source, string current, Guid? invocation = null)
    {
        var match = Calls(source,current).FirstOrDefault(s => invocation == null || s.Identity.Invocation == invocation);
        if (match != null && (match.Root.Type.Owner != source.Owner || match.Root.Type.Key != source.Type ||
            match.Root.Type.Version != source.Version))
            throw new InvalidDataException($"{source.Instance}.{source.Output} 归档的类型版本不匹配");
        return match;
    }
}
