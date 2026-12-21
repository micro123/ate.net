namespace Ate.Visual;

/// <summary>Trusted host-owned services. No driver handles or writable environment state are exported.</summary>
public sealed record EnvironmentContext(Guid Session,string Project,string Entry,IReadOnlyList<string> Stations);

public interface IEnvironmentService : IDisposable
{
    // May be called concurrently from different stations. Must not wait on the faulting run.
    void Fault(string? resource,string reason);
}

public delegate IEnvironmentService EnvironmentServiceFactory(EnvironmentContext context);

internal sealed class EnvironmentServices : IDisposable
{
    private readonly List<IEnvironmentService> _active=[];

    internal void Open(EnvironmentContext context,IEnumerable<EnvironmentServiceFactory> factories)
    {
        foreach(var factory in factories)
            _active.Add(factory(context) ?? throw new InvalidOperationException("环境服务未返回实例"));
    }

    internal void Fault(string? resource,string reason,Action<string> log)
    {
        foreach(var service in _active)
        {
            try { service.Fault(resource,reason); }
            catch(Exception error) { log("环境故障通知失败 "+error.GetType().Name); }
        }
    }

    public void Dispose()
    {
        List<Exception> errors=[];
        for(int i=_active.Count-1;i>=0;--i)
            try { _active[i].Dispose(); } catch(Exception e) { errors.Add(e); }
        _active.Clear();
        if(errors.Count!=0) throw new AggregateException("环境服务关闭失败",errors);
    }
}
