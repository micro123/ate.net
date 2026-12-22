using System.Globalization;
using System.Text.Json;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Power;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

internal sealed partial class SimulationRuntime
{
    internal static readonly string[] Functions = ["dc","ac","load","monitor"];

    internal static DeviceDomain Function(string name) => name switch
    {
        "dc" => Source, "ac" => StandardDomains.Ac, "load" => Load, "monitor" => StandardDomains.Volts,
        _ => throw new InvalidDataException("未登记的组合仿真功能 " + name)
    };

    public DeviceDomain CompositeDomain(string function) => Function(function);
    public string CompositeSource(CompositeContract api) => CompositePolicy.Source(api);

    private static readonly Lazy<Dictionary<string,DeviceDriver>> ApprovedFunctions =
        new(()=>Functions.ToDictionary(k=>k,k=>Driver(Function(k),"JavaScript")));

    public string CompositeFunction(DeviceDriver driver) =>
        Functions.FirstOrDefault(key => ApprovedFunctions.Value[key] == driver)
        ?? throw new InvalidDataException("组合设备仅支持宿主核准的内置 JavaScript 模板。");

    public void CheckComposite(CompositeDevice model)
    {
        if (model.Ports.Length > 8 || model.PowerLimitW > 1200)
            throw new InvalidDataException("仿真组合设备最多 8 个端口、1200 W 直流总功率。");
        foreach (var port in model.Ports)
        {
            if (port.Id.Length > 12 || port.Id.Contains('-'))
                throw new InvalidDataException("模拟端口使用小写字母开头的英文和数字，最多 12 位。");
            foreach (var f in port.Functions) _ = Function(f);
            if (port.Transitions.Any(t => t.Policy != "off-verify" ||
                t.From is not ("dc" or "load") || t.To is not ("dc" or "load")))
                throw new InvalidDataException("仅允许核准的直流源与负载关断核验交接策略。");
        }
    }

    internal static CompositeDevice[] CompositeExamples() =>
    [
        new("m1",[new("p1",["dc","ac","load"],[],[new("dc","load","off-verify")])],false,150),
        new("m2",[new("p1",["dc","ac","load","monitor"],[["dc","monitor"],["load","monitor"]],
            [new("dc","load","off-verify")]),new("p2",["dc","load"],[],[])],true,200)
    ];
}

internal sealed partial class SimulationBatch
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,CompositePolicy> _composites = new();

    public void CheckReservation(string station, IReadOnlySet<string> roles)
    {
        foreach (var group in _stations[station].Where(b=>b.Composite!=null && roles.Contains(b.Role)).GroupBy(b=>b.Id))
        {
            var uses = group.Select(b=>new DeviceUsage(b.Composite!.Binding.Port,b.Composite.Function,
                b.Composite.Function=="dc" ? b.Point!.Voltage*b.Point.Current : 0)).ToArray();
            _composites[group.Key].CheckNext(uses);
        }
    }

    private Task<ITestDeviceSession> OpenComposite(BoundDevice device, CompositeContract api, TestDeviceInterface contract,
        TestDeviceDefinition definition, CancellationToken token)
    {
        var link = device.Link;
        var simulator = new SimulatedSource(link.Transport=="tcp",link.TimeoutMs,link.Baud,link.Terminator,model:"SIM-COMPOSITE")
        {
            Composite = new CompositeInstrument(api.Model), Fault = Enum.Parse<SourceFault>(link.Fault,true), Monitor = _monitor
        };
        _instruments.Add(simulator);
        _scpi[device.Id]=simulator;
        const string name="sim-composite";
        var plugins=BuiltInDriver.Create("composite", api.Source, contract, ScpiSource.Requirement,name);
        var plan=BuiltInDriver.Bind(simulator.Profile,ScpiSource.Requirement);
        var grant=new ScriptServiceGrant(plugins,name,plan,resolver =>
        {
            var bus=resolver.Get<IScpiService>("scpi");
            return _composites[device.Id]=new CompositePolicy(api,bus,simulator.Id,_environment!=null);
        });
        return new ScriptDeviceExtension(plugins,name,contract.Identity,grant).CreateProvider(contract).OpenAsync(definition,token);
    }
}

// One SCPI service, worker, identity and cleanup path for all functions on a physical simulator.
internal sealed class CompositePolicy(CompositeContract api, IScpiService bus, string id, bool segmented) : IScriptDevicePolicy
{
    private readonly CompositeHistory _history = new(api.Model);
    private readonly HashSet<DeviceUsage> _active = [];
    internal void CheckNext(DeviceUsage[] uses)
    {
        if (api.Model.Conflict(uses) is { } group) throw new InvalidDataException(group);
        foreach (var use in uses)
            if (_history.Conflict(use) is { } error) throw new InvalidDataException(error);
    }
    private Guid _last;
    private TestValue? _observed;
    public IReadOnlyDictionary<string,string[]> Methods { get; } =
        new Dictionary<string,string[]> { ["scpi"]=["query","command"] };

    private static string Command(string method) => method switch
    {
        "setVoltage"=>"VOLT", "setFrequency"=>"FREQ", "setCurrent"=>"CURR",
        "enableOutput" or "enableInput"=>"OUT ON", "disableOutput" or "disableInput"=>"OUT OFF",
        "readback" or "readLoad" or "measureVoltage"=>"READ?",
        _=>throw new InvalidDataException("未授权的组合方法。")
    };

    internal static string Source(CompositeContract contract)
    {
        var methods = new List<string>();
        foreach (var method in contract.Contract.Methods)
        {
            var (port, function, name) = contract.Table[method.Name];
            var prefix = port + ":" + function + ":" + Command(name);
            var input = method.Inputs.SingleOrDefault()?.Name;
            var body = prefix.EndsWith('?') ?
                $"const x = scpi.query(\"{prefix}\").split(',').map(Number); return " + (function switch
                {
                    "monitor"=>"{ voltage:x[0] }",
                    "dc"=>"{ reading:{ voltage:x[0], enabled:x[1]===1 } }",
                    "ac"=>"{ voltage:x[0], frequency:x[1], enabled:x[2]===1 }",
                    "load"=>"{ current:x[0], enabled:x[1]===1 }",
                    _=>throw new InvalidDataException()
                }) + ";" :
                $"scpi.command(\"{prefix}" + (input==null ? "\"" : " \" + arg." + input) + "); return {};";
            methods.Add("    " + method.Name + "(arg) { " + body + " }");
        }
        return "module.exports = {\n"+string.Join(",\n",methods)+"\n};\n";
    }

    public async Task<TestDeviceIdentity> IdentifyAsync(CancellationToken token)
    {
        if (await bus.QueryAsync("*IDN?",token) != $"ATE,SIM-COMPOSITE,{id},1")
            throw new InvalidDataException("组合设备身份不符。");
        return new("sim-composite:"+id,api.Model.Model,api.Table.Keys.ToHashSet(),true);
    }

    public async Task<bool> VerifySafeStateAsync(CancellationToken token) =>
        await bus.QueryAsync("SAFE?",token)=="1";

    internal async Task Reset(CancellationToken token)
    {
        await bus.CommandAsync("ZERO",token);
        if (await bus.QueryAsync("*OPC?",token)!="1" || await bus.QueryAsync("SAFE?",token)!="1")
            throw new IOException($"{api.Model.Model} 未确认全部输出关闭和设定复位。");
        _history.Released(_active);
        _active.Clear();
    }

    private static Dictionary<string,TestValue> Decode(string function,string text)
    {
        var parts=text.Split(',');
        if (parts.Length!=(function=="monitor"?1:function=="ac"?3:2)) throw new InvalidDataException("组合回读字段不完整。");
        TestValue Number(int index,string unit) => double.TryParse(parts[index],NumberStyles.Float,CultureInfo.InvariantCulture,out var x)
            && double.IsFinite(x) ? TestValue.Numeric(x,unit) : throw new InvalidDataException("组合回读值无效。");
        if (function=="monitor") return new(){["voltage"]=Number(0,"V")};
        var state = parts[^1] is "0" or "1" ? TestValue.Bool(parts[^1]=="1") : throw new InvalidDataException("开关状态无效。");
        if (function=="load") return new(){["current"]=Number(0,"A"),["enabled"]=state};
        var values = new Dictionary<string,TestValue>{{"voltage",Number(0,"V")},{"enabled",state}};
        if (function=="dc") return new(){["reading"]=TestValue.Record(values)};
        values["frequency"]=Number(1,"Hz");
        return values;
    }

    public async Task<JsonElement> InvokeAsync(TestDeviceOperation op,int sequence,string alias,string method,
        JsonElement arguments,CancellationToken token)
    {
        var (port,function,name)=api.Table[op.Method];
        var command=port+":"+function+":"+Command(name);
        bool read=command.EndsWith('?');
        if (sequence!=1 || alias!="scpi" || method!=(read?"query":"command") || arguments.GetArrayLength()!=1 ||
            arguments[0].GetString() is not {} text) throw new InvalidDataException("未经授权的组合设备操作。");
        if (op.Inputs.Count>0)
        {
            double expected=op.Inputs.Single().Value.Number;
            if (!text.StartsWith(command+" ",StringComparison.Ordinal) ||
                !double.TryParse(text.AsSpan(command.Length+1),NumberStyles.Float,CultureInfo.InvariantCulture,out var value) ||
                value!=expected) throw new InvalidDataException("组合设备设定与请求不符。");
            command+=" "+expected.ToString("R",CultureInfo.InvariantCulture);
        }
        else if (text!=command) throw new InvalidDataException("禁止跨端口或跨功能访问。");
        var usage = new DeviceUsage(port,function);
        if (segmented && !op.Cleanup && !_active.Contains(usage))
        {
            string? error = api.Model.Conflict([.._active,usage]) ?? _history.Conflict(usage);
            if (error != null) throw new InvalidDataException(error);
            _active.Add(usage);
        }
        op.CheckDispatch();
        string? reply=null;
        if (read) reply=await bus.QueryAsync(command,token);
        else
        {
            await bus.CommandAsync(command,token);
            op.CheckDispatch();
            if (await bus.QueryAsync("*OPC?",token)!="1") throw new IOException("未确认组合设备操作。");
        }
        _last=op.Id;
        _observed=TestValue.Record(reply==null?new Dictionary<string,TestValue>():Decode(function,reply));
        return JsonSerializer.SerializeToElement(reply);
    }

    public void VerifyResult(TestDeviceOperation op,IReadOnlyDictionary<string,TestValue> result)
    {
        if (_last!=op.Id || _observed==null || !_observed.Equals(TestValue.Record(result)))
            throw new InvalidDataException("组合设备应答与脚本返回值不一致。");
    }

    public async Task<IReadOnlyDictionary<string, TestValue>> CleanupAsync(TestDeviceOperation op,string method,
        IReadOnlyDictionary<string,TestValue> inputs,CancellationToken token)
    {
        var (port,function,name)=api.Table[method];
        if (!op.Cleanup || op.Method!=method || inputs.Count!=0 ||
            name is not ("disableOutput" or "disableInput" or "readback" or "readLoad"))
            throw new InvalidOperationException("清理仅允许关闭和核验已选功能。");
        var command=port+":"+function+":"+Command(name);
        await InvokeAsync(op,1,"scpi",command.EndsWith('?')?"query":"command",
            JsonSerializer.SerializeToElement(new[]{command}),token);
        return _observed!.Fields;
    }
}

internal sealed class CompositeInstrument(CompositeDevice model)
{
    private sealed class Channel
    {
        internal double Setting, Frequency=50;
        internal bool Enabled;
        internal double Output => Enabled?Setting:0;
    }

    private readonly Dictionary<(string Port,string Function),Channel> _channels = model.Ports
        .SelectMany(p=>p.Functions.Select(f=>(p.Id,f))).ToDictionary(key=>key,_=>new Channel());
    internal bool Enabled => _channels.Values.Any(c=>c.Enabled);
    internal double Output(string port,string function) => _channels.GetValueOrDefault((port,function))?.Output ?? 0;

    internal async Task<string?> Respond(string command,SimulatedSource instrument,CancellationToken token)
    {
        if (command=="SAFE?") return _channels.Values.All(c=>!c.Enabled && c.Setting==0 && c.Frequency==50) ? "1":"0";
        if (command=="ZERO")
        {
            foreach (var ch in _channels.Values)
            {
                if (instrument.Fault==SourceFault.StuckOn && ch.Enabled) continue;
                ch.Enabled=false; ch.Setting=0; ch.Frequency=50;
            }
            return null;
        }
        var path=command.Split(':',3);
        if (path.Length!=3 || !_channels.TryGetValue((path[0],path[1]),out var channel))
            throw new IOException("未登记的仿真端口。");
        string port=path[0], fn=path[1];
        switch(path[2])
        {
            case "OUT ON":
                channel.Enabled=true;
                if (instrument.Fault==SourceFault.LostEnable) throw new IOException("开启后模拟断开。");
                return null;
            case "OUT OFF":
                if (instrument.Fault!=SourceFault.StuckOn) channel.Enabled=false;
                return null;
            case "READ?":
                if (instrument.Fault==SourceFault.Disconnect) throw new IOException("读取时模拟断开。");
                if (instrument.Fault==SourceFault.Late) await Task.Delay(500,token);
                if (instrument.Fault==SourceFault.Malformed) return "bad-frame";
                var state=channel.Enabled?"1":"0";
                if (fn=="monitor") return Output(port,"dc").ToString("R",CultureInfo.InvariantCulture);
                var output=channel.Output.ToString("R",CultureInfo.InvariantCulture);
                return fn=="ac"?output+","+channel.Frequency.ToString("R",CultureInfo.InvariantCulture)+","+state:output+","+state;
        }
        var set=path[2].Split(' ',2);
        if (set.Length!=2 || !double.TryParse(set[1], NumberStyles.Float, CultureInfo.InvariantCulture,out double value) ||
            !double.IsFinite(value) || value<0) throw new IOException("无效设定值。");
        if (fn=="ac" && set[0]=="FREQ" && value is >=1 and <=1000) channel.Frequency=value;
        else if (fn=="dc" && set[0]=="VOLT" && value<=30 || fn=="ac" && set[0]=="VOLT" && value<=250 ||
                 fn=="load" && set[0]=="CURR" && value<=5) channel.Setting=value;
        else throw new IOException("超出组合设备仿真范围。");
        return null;
    }
}
