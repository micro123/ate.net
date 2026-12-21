using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ate.Scripts;

namespace Ate.Visual;

// Local simulation. A durable intent stays in place from before the first
// state change to verified retirement. Never infer retirement from a timeout.
public sealed record ResourceIntent(string Key, string Resource, Guid Generation, Guid Session, DateTimeOffset Created)
{
    internal static string Root(string storage) => Path.Combine(storage,".environment");
    internal static string FileName(string storage,string key) => Path.Combine(Root(storage),
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToUpperInvariant())))+".hold");
    public static ResourceIntent[] Pending(string storage)
    {
        string path=Root(storage);
        if(!Directory.Exists(path)) return [];
        return Directory.EnumerateFiles(path,"*.hold").Select(file=>{
            ResourceIntent? hold;
            try
            {
                using var stream=File.OpenRead(file);
                if(stream.Length>16384) throw new InvalidDataException("资源占用记录太大，禁止启动");
                hold=JsonSerializer.Deserialize<ResourceIntent>(stream,RunPackage.Strict);
            }
            catch(JsonException error) { throw new InvalidDataException("占用意图损坏，禁止启动",error); }
            if(hold==null || hold.Generation==Guid.Empty || hold.Session==Guid.Empty ||
                string.IsNullOrEmpty(hold.Resource) || string.IsNullOrEmpty(hold.Key) || hold.Key.Split('\u001f')[0]!=hold.Resource ||
                Path.GetFullPath(file)!=Path.GetFullPath(FileName(storage,hold.Key)))
                throw new InvalidDataException("占用意图损坏，禁止启动");
            return hold;
        }).ToArray();
    }
    internal static void CheckAvailable(string storage,IEnumerable<string> resources)
    {
        var names=resources.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(Pending(storage).FirstOrDefault(h=>names.Contains(h.Resource)) is { } hold)
            throw new InvalidOperationException(hold.Resource+" 上次退出未确认，需复核 "+hold.Generation);
    }
    internal void Persist(string storage)
    {
        var path=FileName(storage,Key);
        var temporary=path+"."+Generation+".tmp";
        try
        {
            using(var f=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(f,this);
                f.Flush(true);
            }
            File.Move(temporary,path);
        }
        finally { File.Delete(temporary); }
    }
    internal void Retire(string storage)
    {
        var path=FileName(storage,Key);
        if(JsonSerializer.Deserialize<ResourceIntent>(File.ReadAllBytes(path),RunPackage.Strict)!=this)
            throw new InvalidDataException("占用身份已改变，不能交接");
        File.Delete(path);
    }
    public void Review(string storage,string reason)
    {
        if(string.IsNullOrWhiteSpace(reason) || reason.Length>200) throw new InvalidDataException("需要本机复核原因");
        BenchReservation.Idle(Resource,()=>{
            if(!Pending(storage).Contains(this)) throw new InvalidDataException("复核的占用代次已改变");
            using(var f=new FileStream(Path.Combine(Root(storage),Generation+".review"),FileMode.Create,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(f,new{ Hold=this, Reason=reason, At=DateTimeOffset.UtcNow });
                f.Flush(true);
            }
            Retire(storage);
        });
    }
}

internal sealed class EnvironmentOwner : IDisposable
{
    private EnvironmentSession? _current;
    private bool _closed;
    internal EnvironmentSession Get(string storage,VisualProject project,StationPlan plan)
    {
        lock(this)
        {
            ObjectDisposedException.ThrowIf(_closed,this);
            var current=_current??=new(storage,project,plan);
            if(current.Storage!=Path.GetFullPath(storage)) throw new InvalidOperationException("同一环境不可跨运行目录");
            return current;
        }
    }
    internal ResourceView[] Snapshot() { lock(this) return _current?.Snapshot()??[]; }
    public void Dispose()
    {
        lock(this)
        {
            _closed=true;
            _current?.Close();
        }
    }
}

internal sealed class EnvironmentSession
{
    private sealed class Slot(ResourceBinding binding)
    {
        internal readonly ResourceBinding Binding=binding;
        internal readonly Dictionary<Guid,string> Users=[];
        internal readonly HashSet<string> Waiting=[];
        internal string State="可用", Last="";
        internal ResourceIntent? Intent;
        internal double Value;
    }
    internal readonly Guid Id=Guid.NewGuid();
    internal readonly string Storage;
    internal readonly Dictionary<string,object> Globals=[];
    internal readonly object ValuesGate=new();
    internal long Sequence;
    internal readonly Dictionary<string,ResourceBinding[]> Routes;
    private readonly Dictionary<string,Slot> _slots=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,CancellationTokenSource> _active=[];
    private readonly Dictionary<string,string> _faults=new(StringComparer.OrdinalIgnoreCase);
    private readonly TestEnvironment _env;
    private readonly BenchReservation _owner;
    private readonly object _gate=new();
    private readonly object _logGate=new();
    private TaskCompletionSource _change=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _stopping, _closed;
    private Exception? _closeError;
    private readonly string _events;
    private long _event;

    internal EnvironmentSession(string storage,VisualProject project,StationPlan plan)
    {
        Storage=Path.GetFullPath(storage);
        _env=project.Program!.Environment;
        Routes=plan.Ids.ToDictionary(id=>id,id=>ResourceRules.For(project,plan,id));
        foreach(var b in Routes.Values.SelectMany(r=>r)) _slots.TryAdd(b.Key,new(b));
        Directory.CreateDirectory(ResourceIntent.Root(Storage));
        _events=Path.Combine(ResourceIntent.Root(Storage),Id+".jsonl");
        _owner=new(plan,[..plan.Ids.Select(id=>new StationInput(id,""))],true);
        try
        {
            foreach(var hold in ResourceIntent.Pending(Storage))
                foreach(var slot in _slots.Values.Where(x=>x.Binding.Port.Resource.Equals(hold.Resource,StringComparison.OrdinalIgnoreCase)))
                {
                    slot.State="已隔离";
                    slot.Last="上次退出未确认 "+hold.Generation;
                }
            ValueSpace.Init(_env.Globals,"G.",Globals, key=>Globals[key]);
            Event("环境初始化");
            Actions(_env.Initialize);
        }
        catch
        {
            try { Event("初始化失败"); Actions(_env.Fault); }
            finally { try { Actions(_env.Close); } finally { _owner.Dispose(); } }
            throw;
        }
    }

    internal void Event(string action,string station="",string key="",Guid? generation=null)
    {
        lock(_logGate)
        {
            var entry=new{Sequence=++_event,At=DateTimeOffset.UtcNow,Station=station,Resource=key,Generation=generation,Action=action};
            File.AppendAllText(_events,JsonSerializer.Serialize(entry)+Environment.NewLine);
        }
    }
    private void Pulse()
    {
        _change.TrySetResult();
        _change=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Monitor.PulseAll(_gate);
    }
    internal ResourceView[] Snapshot()
    {
        lock(_gate) return [.._slots.Values.Select(s=>new ResourceView(s.Binding.Key.Replace('\u001f','/'),s.State,
            [..s.Users.Values],[..s.Waiting],s.Value,s.Intent?.Generation??Guid.Empty,s.Last))];
    }
    internal CancellationToken Register(string station,CancellationToken parent)
    {
        lock(_gate)
        {
            if(_stopping || _active.ContainsKey(station)) throw new InvalidOperationException("环境停止中或工位已接纳");
            var stop=CancellationTokenSource.CreateLinkedTokenSource(parent);
            _active.Add(station,stop);
            return stop.Token;
        }
    }
    internal void CheckExtensions(StationInput[] stations)
    {
        lock(_gate)
            foreach(var route in stations.SelectMany(s=>Routes[s.Id]).Where(r=>r.Extension))
                if(_slots[route.Key].State=="已隔离")
                    throw new InvalidOperationException(route.Key+" 已隔离，禁止建立设备会话");
    }
    internal void Leave(string station)
    {
        lock(_gate)
        {
            if(_active.Remove(station,out var source)) source.Dispose();
            Pulse();
        }
    }
    internal void Trip(string reason,string? resource=null)
    {
        lock(_gate)
        {
            if(!_faults.TryAdd(resource??"",reason)) return;
            if(resource==null) _stopping=true;
            foreach(var pair in _active)
                if(resource==null || Routes[pair.Key].Any(b=>b.Port.Resource.Equals(resource,StringComparison.OrdinalIgnoreCase)))
                    _=pair.Value.CancelAsync();
            foreach(var slot in _slots.Values.Where(s=>resource==null || s.Binding.Port.Resource.Equals(resource,StringComparison.OrdinalIgnoreCase)))
            {
                if(slot.State!="已隔离") slot.Last=reason;
                slot.State="已隔离";
            }
            Pulse();
        }
        Event("环境异常 "+reason,key:resource??"");
        Actions(_env.Fault,affected:resource);
    }
    internal void Actions(string[] actions,string? station=null,ProgramStep? call=null,string? affected=null)
    {
        List<Exception> errors=[];
        foreach(string action in actions)
        {
            try
            {
                var parts=action.Split(' ',2);
                if(parts[0]!="log")
                {
                    var role=call?.Roles?.GetValueOrDefault(parts[1],parts[1])??parts[1];
                    var routes=station==null ? Routes.Values.SelectMany(r=>r) : Routes[station].AsEnumerable();
                    foreach(var b in routes.Where(b=>b.Rule.Role==role && (affected==null || b.Port.Resource.Equals(affected,StringComparison.OrdinalIgnoreCase))))
                    {
                        lock(_gate)
                        {
                            var slot=_slots[b.Key];
                            if(parts[0]=="check" && slot.State=="已隔离") throw new InvalidOperationException(slot.Last);
                            if(parts[0]=="reset" && slot.Users.Values.All(s=>s==station) &&
                                slot.Intent!=null && slot.State!="清理中") slot.Value=0;
                        }
                    }
                }
                Event(action,station??"");
            }
            catch(Exception e) { errors.Add(e); }
        }
        if(errors.Count!=0) throw new AggregateException(errors);
    }
    internal void Set(ResourceBinding route,string station,double value)
    {
        lock(_gate)
        {
            var s=_slots[route.Key];
            if(s.State!="使用中" || !s.Users.ContainsValue(station) ||
                route.Rule.Lifetime==ResourceLifetime.Shared && route.Rule.Setpoint!=value)
                throw new InvalidOperationException(route.Key+" 未授权修改");
            s.Value=value;
        }
    }

    internal async Task<Usage?> Acquire(string station,IEnumerable<ResourceBinding> requested,CancellationToken token)
    {
        var slots=requested.Select(r=>_slots[r.Key]).Distinct().ToArray();
        if(slots.Length==0) return null;
        Guid ticket=Guid.NewGuid();
        try
        {
            while(true)
            {
                Task wait;
                lock(_gate)
                {
                    token.ThrowIfCancellationRequested();
                    if(_stopping) throw new OperationCanceledException("环境停止");
                    if(slots.FirstOrDefault(s=>s.State=="已隔离") is { } bad)
                        throw new InvalidOperationException(bad.Binding.Key+" 已隔离 "+bad.Last);
                    if(slots.All(s=>s.State=="可用" || s.State=="使用中" && s.Binding.Rule.Lifetime==ResourceLifetime.Shared))
                    {
                        var created=new List<Slot>();
                        try
                        {
                            foreach(var slot in slots.Where(s=>s.Intent==null))
                            {
                                var b=slot.Binding;
                                var intent=new ResourceIntent(b.Key,b.Port.Resource,Guid.NewGuid(),Id,DateTimeOffset.UtcNow);
                                intent.Persist(Storage);
                                slot.Intent=intent;
                                created.Add(slot);
                            }
                            foreach(var slot in slots) Event("取得 "+ticket,station,slot.Binding.Key,slot.Intent!.Generation);
                        }
                        catch
                        {
                            foreach(var s in created) { s.Intent!.Retire(Storage); s.Intent=null; }
                            throw;
                        }
                        foreach(var slot in slots)
                        {
                            slot.State="使用中";
                            slot.Last="取得 "+ticket;
                            slot.Users.Add(ticket,station);
                            if(slot.Binding.Rule.Lifetime==ResourceLifetime.Shared) slot.Value=slot.Binding.Rule.Setpoint;
                        }
                        return new Usage(this,slots.Select(s=>s.Binding.Key).ToArray(),ticket,station);
                    }
                    foreach(var slot in slots)
                        if(slot.Waiting.Add(station)) Event("等待 "+ticket,station,slot.Binding.Key,slot.Intent?.Generation);
                    wait=_change.Task;
                }
                await wait.WaitAsync(token).ConfigureAwait(false);
            }
        }
        finally { lock(_gate) foreach(var s in slots) s.Waiting.Remove(station); }
    }

    internal sealed class Usage(EnvironmentSession owner,string[] keys,Guid ticket,string station) : IAsyncDisposable
    {
        private Task? _release;
        public ValueTask DisposeAsync()
        {
            lock(this) return new(_release??=owner.Release(keys,ticket,station));
        }
    }
    private async Task Release(string[] keys,Guid ticket,string station)
    {
        List<Slot> clean=[];
        lock(_gate)
        {
            foreach(var key in keys)
            {
                var s=_slots[key];
                if(!s.Users.Remove(ticket)) continue;
                if(s.State!="已隔离") s.Last="释放 "+ticket;
                if(s.Users.Count!=0 || s.State=="已隔离") continue;
                if(s.Binding.Rule.HoldUntilClose) { s.State="可用"; continue; }
                s.State="清理中";
                clean.Add(s);
            }
            Pulse();
        }
        try
        {
            foreach(var key in keys) Event("释放 "+ticket,station,key);
        }
        finally { await Clean(clean,station).ConfigureAwait(false); }
    }

    private async Task Clean(IEnumerable<Slot> slots,string station)
    {
        List<Exception> errors=[];
        foreach(var s in slots)
        {
            var b=s.Binding;
            try
            {
                var intent=s.Intent!;
                Event("正在确认关断",station,b.Key,intent.Generation);
                if(b.Rule.CleanupDelayMs>0) await Task.Delay(b.Rule.CleanupDelayMs).ConfigureAwait(false);
                lock(_gate)
                {
                    if(s.Intent!=intent || s.State!="清理中" || s.Users.Count!=0 || b.Rule.RefuseCleanup)
                        throw new InvalidOperationException(b.Key+" 清理未确认");
                    s.Value=0;
                    VerifyReset(s);
                    Event("清理已确认",station,b.Key,intent.Generation);
                    intent.Retire(Storage);
                    s.State="可用";
                    s.Last="清理已确认";
                    s.Intent=null;
                    Pulse();
                }
            }
            catch(Exception e)
            {
                errors.Add(e);
                try { Trip(e.Message,b.Port.Resource); } catch(Exception secondary) { errors.Add(secondary); }
            }
        }
        if(errors.Count>0) throw new AggregateException("设备清理失败",errors);
    }
    private static void VerifyReset(Slot s)
    {
        if(s.Value!=0) throw new InvalidOperationException("模拟状态未复位");
    }
    internal void Close()
    {
        lock(_gate)
        {
            if(_closed) { if(_closeError!=null) throw _closeError; return; }
            _stopping=true;
            Pulse();
            while(_active.Count!=0 || _slots.Values.Any(s=>s.State=="清理中" || s.Users.Count>0))
                Monitor.Wait(_gate);
        }
        var errors=new List<Exception>();
        try
        {
            try { Actions(_env.Close); } catch(Exception e) { errors.Add(e); }
            foreach(var fault in _faults) errors.Add(new InvalidOperationException(fault.Key+" "+fault.Value));
            var held=_slots.Values.Where(s=>s.Intent!=null && s.State=="可用").ToArray();
            foreach(var s in held) s.State="清理中";
            try { Clean(held,"").GetAwaiter().GetResult(); } catch(Exception e) { errors.Add(e); }
            foreach(var s in _slots.Values)
            {
                if(s.Intent!=null) errors.Add(new InvalidOperationException(s.Binding.Key+" 状态未确认"));
                else s.State="已关闭";
            }
            Event(errors.Count==0?"环境已关闭":"环境清理未确认");
            if(errors.Count>0) throw new AggregateException(errors);
        }
        catch(Exception e) { _closeError=e; throw; }
        finally { _closed=true; _owner.Dispose(); }
    }
}
