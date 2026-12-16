using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

internal static class PcsComparison
{
    private static string Definition(VisualProject project)
    {
        var p = project.Pcs!;
        var definition = p with
        {
            Session = p.Session with { Serial = "", Date = null, Inspector = "" },
            Evidence = [],
            Measurements = p.Measurements?.Select(m => m with
            {
                Reference = "",
                Values = m.Values.Select((v,i) => m.Spec.Fields[i].Parameter ? v : 0d).ToArray()
            }).ToArray(),
            Cases = p.Cases.Select(c => c.Capture is not { } capture ? c : c with
            {
                Capture = capture with { Data = [], StartMs = 0, SourceHash = "", Checksum = "", Timing = null }
            }).ToArray()
        };
        return (project with { Pcs = definition }).Digest();
    }

    internal static bool Compatible(ArchivedRun a, ArchivedRun b)
    {
        if (!a.IntegrityVerified || !b.IntegrityVerified || a.Run.PlanId != b.Run.PlanId ||
            a.Run.PlanVersion != b.Run.PlanVersion ||
            a.Run.Inputs.GetValueOrDefault("pcsMethod")?.Text != b.Run.Inputs.GetValueOrDefault("pcsMethod")?.Text)
            return false;
        if (PlanIdentity.Of(a.Run) == PlanIdentity.Of(b.Run)) return true;
        return a.Snapshot is { Pcs: not null } left && b.Snapshot is { Pcs: not null } right &&
            Definition(left) == Definition(right);
    }

    internal static Dictionary<(string Path,string Label,string Unit,int Index),double> Readings(TestRunResult run)
    {
        var values = new Dictionary<(string,string,string,int),double>();
        foreach (var step in run.Steps)
        {
            string path = step.Invocation.StepPath;
            if (ScriptBench.ReadStep(run.PlanId,step) is { } read)
                values[(path,read.Label,read.Unit,0)] = read.Value;
            var seen = new Dictionary<string,int>();
            foreach (var f in PcsFinding.Read(step.Outputs))
            {
                int index = seen.GetValueOrDefault(f.Name);
                seen[f.Name] = index + 1;
                if (f.Value is { } value) values[(path,f.Name,f.Unit,index)] = value;
            }
        }
        return values;
    }
}
