using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Visual;

namespace Ate.Simulation;

internal enum TrialTiming { Simultaneous, Forward, Reverse }

/// <summary>The same requests drive the Studio preview and the generated executable example.</summary>
internal sealed record CompositeTrial(string PrimaryPort, string SecondFunction, double SecondVoltage,
    TrialTiming Timing, DevicePlacement Placement)
{
    internal string? Conflict(CompositeDevice model, string secondPort)
    {
        var a = new DeviceUsage(PrimaryPort,"dc",120);
        var b = new DeviceUsage(secondPort,SecondFunction,SecondFunction=="dc" ? SecondVoltage*5 : 0);
        if (Placement == DevicePlacement.Separate) return "需要两台不同的仪器。";
        if (model.Conflict([a]) is { } first) return first;
        if (model.Conflict([b]) is { } second) return second;
        return Timing switch
        {
            TrialTiming.Simultaneous => model.Conflict([a,b]),
            TrialTiming.Forward => model.Handoff(a,b),
            _ => model.Handoff(b,a)
        };
    }

    internal VisualProject Example(CompositeDevice model, string secondPort)
    {
        if (Conflict(model,secondPort) is { } why) throw new InvalidDataException(why);
        var second = SecondFunction=="dc" ? "aux" : SecondFunction;
        bool monitor = SecondFunction=="monitor";
        var firstRole = ModuleExample.Role(SimulationRuntime.Source,"supply","uart");
        var otherRole = ModuleExample.Role(SimulationRuntime.Function(SecondFunction),second,"uart");
        var basis = new VisualProject("CompositeDemo",[])
        {
            FaultStation = "",
            DeviceRoles = [firstRole,otherRole],
            Composition = new([model],[
                new("supply",model.Model,"bench",PrimaryPort), new(second,model.Model,"bench",secondPort)
            ],[new(["supply",second],Timing==TrialTiming.Simultaneous,DevicePlacement.Same)],
                [new("supply",24,5),new(second,monitor?0:SecondVoltage,monitor?0:SecondFunction=="load"?3:5)])
        };
        List<Block> Operation(DeviceRole role,double voltage)
        {
            var primitives=role.Driver.Domain.Primitives;
            string id=role.Id;
            List<Block> steps = [];
            if (primitives.Length>1)
            {
                steps.Add(primitives[0].Block(id+"Set",id) with { Value=id=="load"?3:voltage });
                if (id=="ac") steps.Add(primitives[1].Block(id+"Hz",id) with { Value=60 });
                steps.Add(primitives.Single(p=>p.Method.Name is "enableOutput" or "enableInput").Block(id+"On",id));
            }
            var read=primitives.Single(p=>p.Output!=null).Block(id+"Read",id);
            steps.Add(read);
            double expected = id switch
            {
                "load"=>3,
                "monitor"=>Timing==TrialTiming.Simultaneous && PrimaryPort==secondPort?24:0,
                _=>voltage
            };
            steps.Add(new(id+"Check",BlockKind.Check,role.Driver.Domain.Title+"回读",Input:read.Id,
                Low:expected,High:expected,Unit:read.Unit));
            return steps;
        }
        var a = Operation(firstRole,24);
        var b = Operation(otherRole,SecondVoltage);
        if (Timing == TrialTiming.Simultaneous)
            return (basis with { Blocks = [..a[..^2],..b[..^2],..a[^2..],..b[^2..]] }).WithSchema();

        if (Timing == TrialTiming.Reverse) (a,b) = (b,a);
        var steps = a.Concat(b).Select(block=>new ProgramStep(block)).ToArray();
        var item = new ItemMethod("Cycle","模式交接",steps,[],[],[],[],[],[])
            .ArrangeDevices($"first {a[0].Id} {a[^2].Id}\nsecond {b[0].Id} {b[^2].Id}");
        var env = TestEnvironment.Empty with { Segmented=true,
            Resources=[new("supply",ResourceLifetime.Item),new(second,ResourceLifetime.Item)] };
        return new TestProgram(env,new("分时测试",[],[ProgramStep.Call("cycle","交接测试","Cycle")],[],[]),[item]).Apply(basis);
    }
}
