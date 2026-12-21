using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Ate.Scripts;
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
    private readonly CancellationToken _cancel;
    private readonly string _station;
    private readonly EnvironmentSession _session;
    private readonly ResourceBinding[] _routes;
    private readonly bool _whole;
    private readonly ConcurrentDictionary<string,double> _numbers;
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
        EnvironmentSession session,ConcurrentDictionary<string,double> numbers,CancellationToken cancel)
    {
        _session=session;
        _program=program;
        _types=ProgramRules.Symbols(program.Environment);
        _ops=layout.Operations;
        _station=input.Id;
        _routes=session.Routes[_station];
        _whole=_routes.Any(r=>r.Rule.Lifetime is ResourceLifetime.Run or ResourceLifetime.Shared);
        _numbers=numbers;
        _cancel=cancel;
        _values["S.id"]=input.Id;
        _values["S.serial"]=input.Serial;
        _values["S.index"]=(double)(plan.Ids.IndexOf(_station)+1);
        Token=session.Register(_station,cancel);
    }

    private static TestValue Typed(object value, ProgramValue d) => value switch
    {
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
        _ => throw new InvalidDataException("需要标量变量")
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
            var definition=defs.FirstOrDefault(d=>prefix+d.Id==key);
            if(definition==null || definition.Initial=="") throw new InvalidDataException(key+" 未初始化");
            value=new Formula(definition.Initial,Read,true).Evaluate(definition.Type);
            definition.Check(value);
            return dest[key]=value;
        }
        foreach(var d in defs) if(d.Initial!="") Read(prefix+d.Id);
        return new TestVariableScope(defs.Select(d =>
        {
            var key = prefix + d.Id;
            var schema = new TestParameter(key, Typed(d.Sample, d).Kind, Required: false,
                Unit: d.Unit == "" ? null : d.Unit, Minimum: d.Min, Maximum: d.Max, Sensitive: d.Sensitive);
            return new TestVariable(schema, dest.TryGetValue(key, out var value) ? Typed(value, d) : null,
                ReadOnly: d.Access != ValueAccess.Variable);
        }));
    }

    private object Read(string key) => ReadValue(key,true);
    private object ReadValue(string key,bool mapped)
    {
        if(key.StartsWith("N."))
        {
            var id=key[2..];
            if(_active?.Call is { } call) id=$"p__{call.Node.Id.Length}_{call.Node.Id}_{id}";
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
        var v=new Formula(expr,Read,true).Evaluate(target.Type);
        target.Check(v);
        return v;
    }
    private static string Format(object? value,ProgramValue d) => d.Sensitive?"••••":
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
            try { pass=(bool)new Formula(rule.Condition,k=>ReadValue(k,false),true).Evaluate("boolean"); }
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
        foreach(var b in method.Body) _numbers.TryRemove($"p__{id.Length}_{id}_{b.Node.Id}",out _);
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
        if(!_whole)
        {
            var roles=method.Body.Select(p=>call.Roles?.GetValueOrDefault(p.Node.Device,p.Node.Device)??p.Node.Device).ToHashSet();
            var used=_routes.Where(r=>roles.Contains(r.Rule.Role)).ToArray();
            var groups=used.Select(r=>r.Rule.Group).Where(group=>group!="").ToHashSet();
            if(used.Any(r=>r.Rule.Lifetime==ResourceLifetime.Item) || groups.Count>0)
                _item=await _session.Acquire(_station,_routes.Where(r=>roles.Contains(r.Rule.Role)||groups.Contains(r.Rule.Group)),token);
        }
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
            if(_whole) _run=await _session.Acquire(_station,_routes,token);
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
        var route=_routes.SingleOrDefault(r=>r.Rule.Role==StationPlan.Role(b));
        if(route==null || _whole || _item!=null) return null;
        return await _session.Acquire(_station,_routes.Where(r=>r==route||route.Rule.Group!=""&&route.Rule.Group==r.Rule.Group),token);
    }
    internal void SetDevice(Block b,double value)
    {
        if(_routes.FirstOrDefault(r=>r.Rule.Role==StationPlan.Role(b)) is { } route) _session.Set(route,_station,value);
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
                var value=new Formula(step.Expression,Read,true).Evaluate(d.Type);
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
            if(_entered && (run==null || run.Callbacks?.Any(c=>c.Safety==TestCallbackSafety.Unconfirmed)==true ||
                run.Operations?.Any(o=>o.StateKnown==false)==true || run.CleanupDurability?.Any(d=>d.UndurableCleanup)==true))
                foreach(var route in _routes.Where(x=>x.Extension)) _session.Trip("设备状态未确认",route.Port.Resource);
        }
        finally
        {
            try { await Return(false,default); }
            finally { try { await Release(); } finally { _session.Leave(_station); } }
        }
    }
}
