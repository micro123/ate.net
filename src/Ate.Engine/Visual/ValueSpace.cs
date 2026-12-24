using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Ate.Scripts;
using Ate.Devices;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

// One instance per admitted DUT. Locals and item outputs never live on the frozen definition.
internal sealed class ValueSpace
{
    private readonly TestProgram _program;
    private readonly Dictionary<string,ProgramValue> _types;
    // Built-in station metadata, returned ports and immutable invocation arguments.
    private readonly Dictionary<string,object> _values=new(), _locals=new();
    private TestVariableScope _stationValues = new([]);
    private TestVariableScope _localValues = new([]);
    private readonly Dictionary<string,ProgramOp> _ops;
    private readonly ILookup<(string Call,string? Scope),string> _deviceRoles;
    private bool _returnSupply, _returnLoad;
    private readonly CancellationToken _cancel;
    private readonly string _station;
    private readonly EnvironmentSession _session;
    private readonly DeviceExecution? _equipment;
    private readonly ResourceBinding[] _routes;
    private readonly bool _whole;
    private readonly ResourceBinding[] _held;
    private readonly ResourceBinding[] _short;
    private readonly ConcurrentDictionary<string,double> _numbers;
    private readonly ConcurrentDictionary<string,TestValue> _artifacts=new();
    internal void Capture(string key,TestValue? value)
    {
        if(value==null) _artifacts.TryRemove(key,out _);
        else _artifacts[key]=value;
    }
    private ProgramOp? _active;
    private bool _entered, _done, _failed;
    private Guid _invocation;
    private string? _error;
    private IAsyncDisposable? _run, _item;
    private readonly List<string> _changes=[];
    internal bool Stopped {get;private set;}
    internal CancellationToken Token {get;}
    internal bool Cleaning(string id)=>_ops[id].Phase is ProgramPhase.Cleanup or ProgramPhase.Fault;
    internal bool Setup(string id)=>_ops[id].Phase==ProgramPhase.Setup;
    internal ValueSpace(TestProgram program,ProgramLayout layout,StationInput input,StationPlan plan,
        EnvironmentSession session,ConcurrentDictionary<string,double> numbers,CancellationToken cancel,DeviceExecution? equipment=null, ExecutionSelection? selection=null)
    {
        _equipment=equipment;
        _session=session;
        _program=program;
        _types=ProgramRules.Symbols(program.Environment);
        _ops=layout.Operations;
        _deviceRoles=layout.Blocks.Where(b=>_ops[b.Id] is {Edge:Boundary.None,Call:not null} && StationPlan.Role(b)!=null)
            .ToLookup(b=>(_ops[b.Id].Call!.Node.Id,_ops[b.Id].Scope),b=>StationPlan.Role(b)!);
        _station=input.Id;
        _routes=session.Routes[_station];
        if (selection is { Partial:true })
        {
            _routes = [.._routes.Where(r => selection.ActiveRoles.Contains(r.Rule.Role))];
        }
        _whole=!program.Environment.Segmented && _routes.Any(r=>r.Rule.Lifetime is ResourceLifetime.Run or ResourceLifetime.Shared);
        _held=_whole?_routes:[.._routes.Where(r=>r.Rule.Lifetime is ResourceLifetime.Run or ResourceLifetime.Shared)];
        _short=[.._routes.Except(_held)];
        _numbers=numbers;
        _cancel=cancel;
        _values["S.id"]=input.Id;
        _values["S.serial"]=input.Serial;
        _values["S.index"]=(double)(plan.Ids.IndexOf(_station)+1);
        Token=session.Register(_station,cancel,_routes);
    }

    private static TestValue Typed(object value, ProgramValue d) => value switch
    {
        TestValue structured => structured,
        double n => TestValue.Numeric(n, d.Unit == "" ? null : d.Unit),
        bool b => TestValue.Bool(b),
        string s => TestValue.String(s),
        _ => throw new InvalidDataException(d.Id + " 类型无效")
    };

    private static object Scalar(TestValue value) => value.Kind switch
    {
        TestValueKind.Number => value.Number,
        TestValueKind.Boolean => value.Boolean,
        TestValueKind.Text => value.Text!,
        _ => value
    };

    private TestVariableScope Scope(string key) => key[..2] switch
    {
        "G." => _session.Globals,
        "S." => _stationValues,
        "L." => _localValues,
        _ => throw new InvalidOperationException("未知变量作用域 " + key)
    };

    internal static TestVariableScope Init(ProgramValue[] defs,string prefix,Dictionary<string,object> dest,Func<string,object> external)
    {
        object Read(string key)
        {
            if(!key.StartsWith(prefix,StringComparison.Ordinal)) return external(key);
            if(dest.TryGetValue(key,out var value)) return value;
            var cut=key.LastIndexOf('.');
            if(cut>=prefix.Length && defs.Any(d=>prefix+d.Id==key[..cut] && d.Structured))
                return Field((TestValue)Read(key[..cut]),key[(cut+1)..]);
            var definition=defs.FirstOrDefault(d=>prefix+d.Id==key);
            if(definition==null || definition.Initial=="") throw new InvalidDataException(key+" 未初始化");
            value=definition.Evaluate(definition.Initial,Read);
            definition.Check(value);
            return dest[key]=value;
        }
        foreach(var d in defs) if(d.Initial!="") Read(prefix+d.Id);
        return new TestVariableScope(defs.Select(d =>
        {
            var key = prefix + d.Id;
            var schema = new TestParameter(key, d.Kind, Required: false,
                Unit: d.Type!="number" || d.Unit == "" ? null : d.Unit, Minimum: d.Min, Maximum: d.Max, Sensitive: d.Sensitive);
            return new TestVariable(schema, dest.TryGetValue(key, out var value) ? Typed(value, d) : null,
                ReadOnly: d.Access != ValueAccess.Variable);
        }));
    }

    private static double Field(TestValue collection,string member)
    {
        if(collection.Fields.TryGetValue(member,out var value)) return value.Number;
        if(member.StartsWith("at") && int.TryParse(member.AsSpan(2),out var index) && index>=0 && index<collection.Items.Count)
            return collection.Items[index].Number;
        throw new InvalidDataException("不存在字段或索引 "+member);
    }

    private object Read(string key) => ResolveField(key,true);
    private object ResolveField(string key,bool mapped)
    {
        if(key.Count(c=>c=='.')>=2)
        {
            var cut=key.LastIndexOf('.');
            var name=key[..cut];
            var member=key[(cut+1)..];
            if(_types.TryGetValue(name,out var type) && type.Type is "array" or "record" && ReadValue(name,mapped) is TestValue collection)
            {
                return Field(collection,member);
            }
        }
        return ReadValue(key,mapped);
    }
    private object ReadValue(string key,bool mapped)
    {
        if(key.StartsWith("N."))
        {
            var id=key[2..];
            if(_active?.Call is { } call) id=$"p__{call.Node.Id.Length}_{call.Node.Id}_{id}";
            if(_artifacts.TryGetValue(id,out var artifact)) return artifact;
            if(_numbers.TryGetValue(id,out var n)) return n;
        }
        if(_locals.TryGetValue(key,out var value)) return value;
        if(mapped) key=_active?.Resolve(key)??key;
        if (_values.TryGetValue(key,out value)) return value;
        if (key[..2] is "G." or "S." or "L." && Scope(key).TryRead(key, out var stored)) return Scalar(stored!);
        throw new InvalidDataException("本次没有有效值 "+key);
    }
    private object Eval(string expr,ProgramValue target)
    {
        var v=target.Evaluate(expr,Read);
        target.Check(v);
        return v;
    }
    private static string Format(object? value,ProgramValue d) => d.Sensitive?"••••":
        value is TestValue {Kind:TestValueKind.Array} a?$"数组[{a.Items.Count}]":
        value is TestValue {Kind:TestValueKind.Record} r?$"记录[{r.Fields.Count}]":
        value==null?"未赋值":Convert.ToString(value,CultureInfo.InvariantCulture)!;
    private TestVariableWrite Write(string key, object value, ProgramStep? step = null)
    {
        var d = ProgramRules.Find(_types, key);
        if (d.Access != ValueAccess.Variable || key.StartsWith("G.") && !d.Writable)
            throw new InvalidOperationException("禁止写入 " + key);
        var operation = step?.Update switch
        {
            null or ValueUpdate.Set => TestVariableOperation.Set,
            ValueUpdate.Add => TestVariableOperation.Add,
            ValueUpdate.Min => TestVariableOperation.Min,
            ValueUpdate.Max => TestVariableOperation.Max,
            ValueUpdate.CompareExchange => TestVariableOperation.CompareExchange,
            _ => throw new InvalidOperationException("未知变量操作")
        };
        if (operation is TestVariableOperation.Set or TestVariableOperation.CompareExchange) d.Check(value);
        return new(key, Typed(value, d), operation,
            operation == TestVariableOperation.CompareExchange ? Typed(Eval(step!.Expected, d), d) : null);
    }

    private void Record(TestVariableChange change)
    {
        var d = _types[change.Name];
        var old = change.Before == null ? null : Scalar(change.Before);
        var entry = $"{++_session.Sequence} {change.Name} {Format(old,d)} → {Format(Scalar(change.After),d)}";
        _session.Event(entry, _station, generation: _invocation);
        _changes.Add(entry);
    }

    private void CheckConstraints()
    {
        foreach(var rule in _program.Environment.Constraints)
        {
            bool pass;
            try { pass=(bool)new Formula(rule.Condition,k=>ResolveField(k,false),true).Evaluate("boolean"); }
            catch { pass=false; }
            if(pass) continue;
            string reason="运行约束失效 "+rule.Title;
            if(rule.Environment) _session.Trip(reason);
            throw new InvalidOperationException(reason);
        }
    }
    private async Task Enter(ProgramOp op,Guid invocation,CancellationToken token)
    {
        var method=op.Item!;
        var call=op.Call!;
        var id=call.Node.Id;
        foreach(var k in _types.Keys.Where(k=>k.StartsWith("L.")||k.StartsWith("I.")).ToArray()) _types.Remove(k);
        foreach(var d in method.Outputs) _values.Remove("R."+id+"."+d.Id);
        foreach(var b in method.Body)
        {
            string key=$"p__{id.Length}_{id}_{b.Node.Id}";
            _numbers.TryRemove(key,out _);
            _artifacts.TryRemove(key,out _);
        }
        lock(_session.ValuesGate)
        {
            foreach(var d in method.Inputs)
            {
                _types["I."+d.Id]=d;
                _locals["I."+d.Id]=Eval(call.Arguments?.GetValueOrDefault(d.Id,d.Initial)??d.Initial,d);
            }
            _active=op;
            _changes.Add(method.Id+" v"+method.Version+" / "+id);
            foreach(var d in method.Inputs) _changes.Add("I."+d.Id+" = "+Format(_locals["I."+d.Id],d));
            _failed=false;
            _invocation=invocation;
            foreach(var d in method.Locals) _types["L."+d.Id]=d;
            _localValues = Init(method.Locals,"L.",[],Read);
            foreach(var d in method.Locals) _changes.Add("L."+d.Id+" = "+Format(_localValues.TryRead("L."+d.Id, out var local) ? Scalar(local!) : null,d));
        }
        if(!_whole && !method.Body.Any(p=>p.DeviceScope))
        {
            await AcquireDevices(op,token);
        }
    }

    private async Task AcquireDevices(ProgramOp op,CancellationToken token)
    {
        var roles=_deviceRoles[(op.Call!.Node.Id,op.Scope)].ToHashSet();
        var used=_short.Where(r=>roles.Contains(r.Rule.Role)).ToArray();
        var groups=used.Select(r=>r.Rule.Group).Where(group=>group!="").ToHashSet();
        if(op.Edge==Boundary.Acquire || used.Any(r=>r.Rule.Lifetime==ResourceLifetime.Item) || groups.Count>0)
            _item=await _session.Acquire(_station,_short.Where(r=>roles.Contains(r.Rule.Role)||groups.Contains(r.Rule.Group)),token);
    }

    private async Task Return(bool commit,CancellationToken token)
    {
        if(_active is not { Item: { } method, Call: { } call }) return;
        try
        {
            Dictionary<string,object> result=[];
            try
            {
                if(commit) lock(_session.ValuesGate)
                    foreach(var d in method.Outputs) result.Add(d.Id,Eval(d.Initial,d));
            }
            finally
            {
                try
                {
                    // A queued call can be cancelled before any of its devices are granted.
                    _session.Actions(_whole || _item!=null ? method.Cleanup :
                        [..method.Cleanup.Where(a=>a.StartsWith("log ",StringComparison.Ordinal))],_station,call);
                }
                finally
                {
                    if(_item!=null) await _item.DisposeAsync();
                    _item=null;
                }
            }
            if(!commit) return;
            token.ThrowIfCancellationRequested();
            lock(_session.ValuesGate)
            {
                CheckConstraints();
                var writes = (call.Results ?? []).Select(p => Write(p.Value, result[p.Key])).ToArray();
                foreach (var group in writes.GroupBy(w => Scope(w.Name)))
                    foreach (var change in group.Key.Commit(group)) Record(change);
                foreach(var d in method.Outputs)
                {
                    string key="R."+call.Node.Id+"."+d.Id;
                    _values[key]=result[d.Id];
                    _types[key]=d;
                    _changes.Add(key+" = "+Format(result[d.Id],d));
                }
            }
            Stopped|=_failed&&call.StopOnFail;
        }
        finally
        {
            _active=null;
            _locals.Clear();
            _localValues = new([]);
            _item=null;
        }
    }

    internal void Error(Exception error)
    {
        if(error is not OperationCanceledException || !_cancel.IsCancellationRequested)
            Interlocked.CompareExchange(ref _error,error.Message,null);
    }
    internal void Skip(string id)
    {
        var op=_ops[id];
        if(op.Edge==Boundary.Enter)
            foreach(var d in op.Item!.Outputs) _values.Remove("R."+id+"."+d.Id);
    }
    internal async Task<bool> Before(Block b,Guid invocation,CancellationToken token)
    {
        var op=_ops[b.Id];
        if(op.Edge==Boundary.Start)
        {
            if(_held.Length>0) _run=await _session.Acquire(_station,_held,token);
            _entered=true;
            lock(_session.ValuesGate)
            {
                _stationValues = Init(_program.Environment.Station,"S.",new(_values),Read);
                _changes.Add(Snapshot());
            }
        }
        if(!_entered) return false;
        if(Cleaning(b.Id))
        {
            if(op.Edge==Boundary.Exit)
            {
                if(!_done && !Stopped && !_cancel.IsCancellationRequested) _error??="执行中断或超时";
                await Return(false,token);
                _session.Event(_error??(_cancel.IsCancellationRequested?"取消":"清理"),_station);
            }
            if(op.Phase==ProgramPhase.Fault && _error==null) return false;
            if(op.Edge==Boundary.Final && !_routes.Any(x=>x.Extension)) await Release();
            return true;
        }
        lock(_session.ValuesGate) CheckConstraints();
        if(op.Edge==Boundary.Enter) await Enter(op,invocation,token);
        if(op.Edge==Boundary.Acquire)
        {
            if (_item!=null || _active==null) throw new InvalidOperationException("设备占用块不能嵌套。");
            await AcquireDevices(op,token);
            _changes.Add("进入设备占用块 "+op.Scope);
        }
        if(op.Edge==Boundary.Release)
        {
            var usage=Interlocked.Exchange(ref _item,null);
            if(usage!=null) await usage.DisposeAsync();
            _changes.Add("交还设备 "+op.Scope);
        }
        if(op.Edge==Boundary.Return) await Return(true,token);
        if(op.Edge==Boundary.Done) _done=true;
        return true;
    }

    internal double Input(Block block,double input)
    {
        if(_ops[block.Id] is not { Edge:Boundary.None, Step: { Expression.Length:>0 } step } || step.Target!="") return input;
        lock(_session.ValuesGate) return (double)new Formula(step.Expression,Read,true).Evaluate("number");
    }
    internal async Task<IAsyncDisposable?> Operation(Block b,CancellationToken token)
    {
        var route=_short.SingleOrDefault(r=>r.Rule.Role==StationPlan.Role(b));
        if(route==null || _whole || _item!=null) return null;
        return await _session.Acquire(_station,_short.Where(r=>r==route||route.Rule.Group!=""&&route.Rule.Group==r.Rule.Group),token);
    }
    private readonly ConcurrentDictionary<Guid,string> _invokedRoles=new();
    internal Task<T> InvokeAsync<T>(Block block,Guid invocation,Func<Task<T>> invoke,CancellationToken token)
    {
        if(!_program.Environment.Segmented) return invoke();
        var route=_short.Single(r=>r.Extension && r.Rule.Role==block.Device);
        _invokedRoles[invocation]=route.Rule.Role;
        return _session.InvokeAsync(route,_station,invoke,token,_equipment!.Restoration(_station,block));
    }
    internal void SetDevice(Block b,double value)
    {
        if(_routes.FirstOrDefault(r=>r.Rule.Role==StationPlan.Role(b)) is not {} route) return;
        _session.Set(route,_station,value);
        bool temporary=_program.Environment.Segmented && route.Rule.Lifetime==ResourceLifetime.Item;
        if (b.Kind==BlockKind.Supply) _returnSupply=temporary;
        if (b.Kind==BlockKind.Load) _returnLoad=temporary;
    }
    internal void ResetReturnedOutputs(ref double supply,ref double load)
    {
        if(_item!=null) return;
        if(_returnSupply) supply=0;
        if(_returnLoad) load=0;
        _returnSupply=_returnLoad=false;
    }
    internal string? After(Block b,TestVerdict verdict,Guid invocation)
    {
        var op=_ops[b.Id];
        lock(_session.ValuesGate)
        {
            if(_active!=null && verdict==TestVerdict.Fail) _failed=true;
            if(_active==null) _invocation=invocation;
            if(op.Edge==Boundary.None && op.Step is { Target.Length:>0 } step)
            {
                var key=op.Resolve(step.Target);
                var d=_types[key];
                var value=d.Evaluate(step.Expression,Read);
                Record(Scope(key).Update(Write(key, value, step)));
            }
            if(!Cleaning(b.Id)) CheckConstraints();
            if(op.Edge!=Boundary.None || _changes.Count>0 || op.Phase==ProgramPhase.Fault)
            {
                var notes=string.Join(" · ",_changes);
                _changes.Clear();
                return $"{_session.Id:N} / {op.Phase} / {_invocation:N} {notes} " +
                    (op.Edge==Boundary.Exit?_error??(_cancel.IsCancellationRequested?"取消":"正常退出"):"");
            }
            return null;
        }
    }
    internal string Snapshot()
    {
        lock (_session.ValuesGate)
        {
            var variables = _session.Globals.Snapshot().Concat(_stationValues.Snapshot()).Concat(_localValues.Snapshot())
                .Select(p => KeyValuePair.Create(p.Key, Scalar(p.Value)));
            return string.Join("  ", variables.Concat(_values).Concat(_locals)
                .Select(pair => pair.Key + "=" + Format(pair.Value, _types[pair.Key])));
        }
    }
    private async Task Release()
    {
        var run=Interlocked.Exchange(ref _run,null);
        if(run!=null) await run.DisposeAsync();
    }
    internal async Task Finish(TestRunResult? run)
    {
        try
        {
            if (_entered) QuarantineUnconfirmed(run);
        }
        finally
        {
            try { await Return(false,default); }
            finally { try { await Release(); } finally { _session.Leave(_station); } }
        }
    }

    private void QuarantineUnconfirmed(TestRunResult? run)
    {
        var callbacks=run?.Callbacks?.Where(c=>c.Safety==TestCallbackSafety.Unconfirmed).ToArray()??[];
        var roles=run?.Operations?.Where(o=>o.StateKnown==false).Select(o=>o.Role).ToHashSet()??[];
        // Segmented calls have a known route and environment-managed handover.
        // Missing attribution or uncertain cleanup still requires a conservative station-wide hold.
        bool all=run==null || run.CleanupDurability?.Any(d=>d.UndurableCleanup)==true;
        if (!all && callbacks.Length==0 && roles.Count==0) return;
        var extensions=_routes.Where(x=>x.Extension).ToArray();
        foreach(var callback in callbacks)
            if(_invokedRoles.TryGetValue(callback.Invocation.InvocationId,out var role)) roles.Add(role);
            else all=true;
        all |= !_program.Environment.Segmented || roles.Any(role=>!extensions.Any(r=>r.Rule.Role==role));
        foreach(var route in extensions)
            if(all || roles.Contains(route.Rule.Role)) _session.Trip("设备状态未确认",route.Port.Resource);
    }
}
