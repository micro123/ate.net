using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

internal static class PcsComparison
{
    private static string Definition(VisualProject project)
    {
        var p = project.InspectionPlan()!;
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
        if (project.Inspections == null) return (project with { Pcs = definition }).Digest();
        var owned = project.Inspections.Scopes.Select(scope => scope.Table).ToHashSet();
        return (project with
        {
            Pcs=definition,Inspections=null,Display=null,Tables=project.Tables!.Where(t => !owned.Contains(t.Key)).ToArray()
        }).Digest();
    }

    internal static bool Compatible(ArchivedRun a, ArchivedRun b)
    {
        if (!a.IntegrityVerified || !b.IntegrityVerified || a.Run.PlanId != b.Run.PlanId ||
            a.Run.PlanVersion != b.Run.PlanVersion || a.Run.Simulation != b.Run.Simulation ||
            a.Run.Inputs.GetValueOrDefault("omittedItems")?.Text != b.Run.Inputs.GetValueOrDefault("omittedItems")?.Text ||
            a.Run.Inputs.GetValueOrDefault("pcsMethod")?.Text != b.Run.Inputs.GetValueOrDefault("pcsMethod")?.Text ||
            a.Run.Inputs.GetValueOrDefault("inspectionMethod")?.Text != b.Run.Inputs.GetValueOrDefault("inspectionMethod")?.Text)
            return false;
        if (PlanIdentity.Of(a.Run) == PlanIdentity.Of(b.Run)) return true;
        return a.Snapshot is { } left && b.Snapshot is { } right &&
            left.InspectionPlan() != null && right.InspectionPlan() != null &&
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
            foreach (var line in Components.ComponentLine.Read(step.Outputs))
            {
                int index = seen.GetValueOrDefault(line.Name);
                seen[line.Name] = index + 1;
                if (line.Number is { } number) values[(path,line.Name,line.Unit,index)] = number;
            }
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
