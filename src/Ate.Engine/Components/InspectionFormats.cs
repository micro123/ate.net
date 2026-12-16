using System.Text.Json;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Components;

public sealed record InspectionInput(InspectionScope Scope,InspectionSection Section,JsonElement Settings,
    InspectionCase[] Conditions,InspectionReading[] Readings,InspectionEvidence[] Evidence,SignalRecord[] Records);

// A format adapter reads the stored fields and handles the host's checklist and per-record rules.
// Only a separately registered algorithm may supply the optional speciality calculation.
internal interface IInspectionFormat
{
    void Validate(VisualProject project);
    string[] ExpectedLabels(InspectionScope scope);
    ComponentResult Review(InspectionInput input,TestValue rows,ComponentResult? calculated,CancellationToken token);
}

internal static class InspectionFormats
{
    internal static IInspectionFormat Resolve(string format) => format switch
    {
        PcsLibrary.Format => PcsFiles.Adapter,
        _ => throw new InvalidDataException("未安装的检测记录格式 "+format)
    };

    internal static InspectionInput For(VisualProject project,ComponentDefinition node,InspectionScope scope)
    {
        var set = project.Inspections!;
        var section = set.Library(project).Content.Catalog!.Sections.Single(s => s.Node == node.Key);
        var table = project.Tables!.Single(t => t.Key == scope.Table);
        var checks = section.Checks.Select(c => c.Key).ToHashSet();
        var forms = section.Forms.Select(f => f.Key).ToHashSet();
        // The module cannot write into the frozen project, or inspect another section.
        return new(scope,section with
        {
            Checks=section.Checks.ToArray(),Modes=section.Modes.ToArray(),Channels=section.Channels.ToArray(),
            Forms=section.Forms.Select(f => f with { Fields=f.Fields.Select(p => p with { Choices=p.Choices?.ToArray() }).ToArray() }).ToArray()
        },set.Settings,set.Conditions.Where(c => c.Clause == scope.Clause).ToArray(),
            set.Readings.Where(r => forms.Contains(r.Form)).Select(r => r with { Values=r.Values.ToArray() }).ToArray(),
            set.Evidence.Where(e => checks.Contains(e.Key)).Select(e =>
                e.File is not { } f ? e : e with { File=f with { Content=f.Content.ToArray() } }).ToArray(),
            table.Records.Select(r => r with
            {
                Columns=r.Columns.ToArray(),Data=r.Data.ToArray(),
                Timing=r.Timing is { } t ? t with { Times=t.Times.ToArray() } : null
            }).ToArray());
    }
}
