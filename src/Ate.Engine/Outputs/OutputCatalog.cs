using Ate.Visual;
using Ate.Components;

namespace Ate.Outputs;

public static class OutputCatalog
{
    public const string Run = "ate.run";

    public static OutputPort[] For(VisualProject project)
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
                foreach (var output in node.Outputs)
                    list.Add(new(b.Id,output.Key,b.Title + " · " + output.Title,ComponentRules.Effective(node,call,output)));
            }
            if (b.Kind == BlockKind.Capture)
                list.Add(new(b.Id, "wave", b.Title, OutputType.Channel("V")));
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
