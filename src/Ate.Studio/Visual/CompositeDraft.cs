using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Simulation;

namespace Ate;

// Incomplete rows and temporarily disabled combinations stay in the editor.
// Only normalized, host-checked declarations can enter a project or a model file.
internal sealed class CompositeDraft
{
    internal CompositeDevice Model { get; private set; }
    internal string Power;
    internal string SelectedPort;
    internal CompositePort Port => Model.Port(SelectedPort);
    internal readonly HashSet<string> Exclusive = [];
    internal bool Modified;
    internal CompositeTrial Trial;

    internal CompositeDraft(CompositeDevice model)
    {
        Model = model with { Ports = [..model.Ports.Select(p=>p with {
            AllowTogether=[..p.AllowTogether.Where(r=>r.Length>1)] })] };
        Power = model.PowerLimitW.ToString("G",CultureInfo.InvariantCulture);
        SelectedPort = model.Ports[0].Id;
        foreach (var p in Model.Ports.Where(p=>p.AllowTogether.IsEmpty)) Exclusive.Add(p.Id);
        Trial = new(model.Ports.FirstOrDefault(p=>p.Functions.Contains("dc"))?.Id ?? SelectedPort,
            "load",12,TrialTiming.Simultaneous,DevicePlacement.Same);
    }

    internal void Change(CompositeDevice model)
    {
        Model = model;
        Modified = true;
    }

    internal void Change(CompositePort port) =>
        Change(Model with { Ports=Model.Ports.Replace(Model.Port(port.Id),port) });

    internal void SetFunction(CompositePort port,string key,bool enabled)
    {
        var functions = SimulationRuntime.Functions.Where(f=>f==key?enabled:port.Functions.Contains(f)).ToImmutableArray();
        var next = port with
        {
            Functions=functions,
            AllowTogether=enabled?port.AllowTogether:[..port.AllowTogether.Select(row=>row.Remove(key)).Where(row=>row.Length>1)],
            Transitions=[..port.Transitions.Where(t=>t.From!=key && t.To!=key)]
        };
        if (next.AllowTogether.IsEmpty) Exclusive.Add(port.Id);
        Change(next);
    }

    internal void AddPort(bool copy)
    {
        if (Model.Ports.Length>=8) throw new InvalidDataException("最多添加 8 个模拟端口。");
        string id=Enumerable.Range(1,9).Select(i=>"p"+i).First(n=>Model.Ports.All(p=>p.Id!=n));
        var current=Port;
        var port=copy ? current with {Id=id} : new CompositePort(id,["dc"],[],[]);
        if (!copy || Exclusive.Contains(current.Id)) Exclusive.Add(id);
        Change(Model with {Ports=Model.Ports.Add(port)});
        SelectedPort=id;
    }

    internal void RemovePort(CompositePort port)
    {
        if (Model.Ports.Length==1) throw new InvalidDataException("至少保留一个端口。");
        Change(Model with {Ports=Model.Ports.Remove(port)});
        Exclusive.Remove(port.Id);
        if (SelectedPort==port.Id) SelectedPort=Model.Ports[0].Id;
        if (Trial.PrimaryPort==port.Id) Trial=Trial with {PrimaryPort=SelectedPort};
    }

    internal CompositeDevice Build()
    {
        if (!double.TryParse(Power,NumberStyles.Float,CultureInfo.InvariantCulture,out double limit) ||
            !double.IsFinite(limit) || limit is <=0 or >1200)
            throw new InvalidDataException("请输入大于 0 且不超过 1200 W 的直流总功率。");
        CompositePort Compile(CompositePort p)
        {
            if (p.Functions.IsEmpty) throw new InvalidDataException($"{p.Id} 至少需要一个功能。");
            if (Exclusive.Contains(p.Id)) return p with { AllowTogether=[] };
            if (p.AllowTogether.IsEmpty) throw new InvalidDataException($"{p.Id} 请添加组合或选择全部互斥。");
            for (int i=0;i<p.AllowTogether.Length;i++)
                if (p.AllowTogether[i].Length<2)
                    throw new InvalidDataException($"{p.Id} 组合 {i+1} 还需选择 {2-p.AllowTogether[i].Length} 项。");
            return p.Normalize();
        }
        var model=Model with {Ports=[..Model.Ports.Select(Compile)],PowerLimitW=limit};
        Check(model);
        return model;
    }

    private static void Check(CompositeDevice model)
    {
        model.Validate();
        DeviceHost.Current.CheckComposite(model);
    }

    private sealed record FileModel(int Schema,CompositeDevice Model);
    internal static CompositeDevice Load(string path)
    {
        var bytes=RunPackage.ReadSnapshot(path,256*1024,default);
        if (JsonSerializer.Deserialize<FileModel>(bytes,RunPackage.Strict) is not { Schema:1, Model: { } model })
            throw new InvalidDataException("组合型号文件格式无效。");
        Check(model);
        return model;
    }

    internal static void Save(string path,CompositeDevice model,bool script)
    {
        Check(model);
        string content = script ? CompositePolicy.Source(new(model)) :
            JsonSerializer.Serialize(new FileModel(1,model),new JsonSerializerOptions(RunPackage.Strict) {WriteIndented=true});
        var temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,content); File.Move(temp,path,true); }
        finally { File.Delete(temp); }
    }
}
