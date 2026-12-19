using Ate.Visual;
using Ate.Components;

namespace Ate.Outputs;

public static class OutputCatalog
{
    public const string Run = "ate.run";

    // Ephemeral display only. The source project, its digest, and all execution ports are unchanged.
    public static ViewPage[] RawPages(OutputPort[] ports,Func<OutputPort,bool>? available=null)
    {
        var series=ports.Where(p => p.Output=="values").Select(p => p.Instance).ToHashSet();
        var usable=ports.Where(p => p.Instance!=Run && !(p.Output=="reading" && series.Contains(p.Instance)) &&
            (available==null || available(p)));
        static string Fit(string text,int count)
        {
            var label=new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            if (label.Length<=count) return label;
            int end=char.IsHighSurrogate(label[count-2]) ? count-2 : count-1;
            return label[..end]+"…";
        }
        return usable.Select((p,i) =>
        {
            string caption=Fit($"{p.Title} · {p.Instance}/{p.Output}",96);
            string name=Fit($"{i+1}   {caption}",64);
            return new ViewPage("raw"+i,name,[PageView.Create("raw",caption,p,ViewSelection.For(p),0,0,w:12,h:8)]);
        }).ToArray();
    }

    public static OutputPort[] For(VisualProject project) =>
        Declared(project).Select(p => p with { Type = p.Type.PublicType() }).ToArray();

    // Used only to check a complete value before projecting it into a public snapshot.
    internal static OutputPort[] Declared(VisualProject project)
    {
        var list = new List<OutputPort>
        {
            new(Run, "progress", "运行进度", OutputType.Basic(OutputKind.Progress)),
            new(Run, "state", "工位状态", OutputType.Basic(OutputKind.Status)),
            new(Run, "verdict", "整体结论", OutputType.Basic(OutputKind.Verdict)),
            new(Run, "serial", "序列号", OutputType.Basic(OutputKind.Identifier))
        };
        var disabled = project.DisabledSteps();
        foreach (var block in project.Blocks)
        {
            if (disabled.Contains(block.Id)) continue;
            var b = project.Resolve(block);
            if (b.Component is { } call)
            {
                var node = project.ResolveComponent(call);
                var pin = project.Libraries!.Single(l => l.Pin.Id == call.Package).Pin;
                foreach (var output in node.Outputs)
                    list.Add(new(b.Id,output.Key,b.Title + " · " + output.Title,ComponentRules.Effective(node,call,output))
                        { Library = pin, Component = node.Key });
            }
            if (b.Kind == BlockKind.Capture || b.Kind == BlockKind.Device && b.Wave)
                list.Add(new(b.Id, "wave", b.Title, OutputType.Channel(b.Kind == BlockKind.Device ? b.Unit : "V")));
            else if (b.HasOutput && !b.Wave && b.Kind != BlockKind.Wait)
            {
                OutputLimits? limits = b.Judge ? new(b.Low,b.High) : null;
                list.Add(new(b.Id, "values", b.Title, OutputType.Readings(b.Unit,limits)));
                list.Add(new(b.Id, "reading", b.Title + " · 本次", OutputType.Reading(b.Unit,limits)));
            }
        }
        return list.ToArray();
    }
}
