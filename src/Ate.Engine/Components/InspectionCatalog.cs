using Ate.Outputs;

namespace Ate.Components;

// The catalogue contains reusable descriptions only. References to recordings and signatures belong to InspectionSet.
public sealed record InspectionPanel(string Key,string Title);
public sealed record InspectionCheck(string Key,string Prompt);
public sealed record InspectionLimit(string Name,string Rule,double Lower);
public sealed record InspectionField(string Title,string Unit,double Minimum,double Maximum,bool Integer,bool Parameter,string[]? Choices)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public InspectionLimit? Limit { get; init; }
}
public sealed record InspectionForm(string Key,string Title,string Hint,InspectionField[] Fields);
public sealed record InspectionSection(string Node,string Group,string Method,string Requirement,
    string[] Modes,bool Factory,InspectionCheck[] Checks,InspectionForm[] Forms,string[] Channels);
public sealed record InspectionCatalog(string Format,string Calculation,string Caption,string StartLabel,int Stations,
    InspectionPanel[] Panels,InspectionSection[] Sections)
{
    internal void Check(ComponentLibrary library)
    {
        static bool Title(string value,int length=128) =>
            !string.IsNullOrWhiteSpace(value) && value.Length <= length && !value.Any(char.IsControl);

        if (!LibraryFile.Name(Format) || !LibraryFile.Caption(Calculation) || !Title(Caption,32) ||
            !Title(StartLabel,10) || Stations is not (1 or 4) || Panels is not { Length:>=1 and <=32 } ||
            Panels.Any(p => p == null || !OutputType.Id(p.Key) || !Title(p.Title,32)) ||
            Panels.DistinctBy(p => p.Key).Count() != Panels.Length ||
            Sections is not { Length:>=1 and <=128 } || Sections.Any(s => s == null) ||
            Sections.DistinctBy(s => s.Node).Count() != Sections.Length)
            throw new InvalidDataException("检测目录、版本、工位策略或页面无效");

        var checks = new HashSet<string>();
        var forms = new HashSet<string>();
        var clauses = new HashSet<string>();
        foreach (var s in Sections)
        {
            var node = library.Nodes.SingleOrDefault(n => n.Key == s.Node);
            if (node is not { Public:true } || !OutputType.Id(node.Clause,true) || !clauses.Add(node.Clause) ||
                !Title(s.Group) || !Title(s.Method) || !Title(s.Requirement) ||
                s.Modes is not { Length:<=32 } || s.Modes.Any(m => !Title(m,32)) ||
                s.Modes.Distinct().Count() != s.Modes.Length ||
                s.Checks is not { Length:>=1 and <=128 } || s.Forms is not { Length:<=128 } ||
                s.Checks.Any(c => c == null || !OutputType.Id(c.Key) || !checks.Add(c.Key) || !Title(c.Prompt,512)) ||
                s.Channels is not { Length:<=64 } || s.Channels.Any(c => !OutputType.Id(c)) ||
                s.Channels.Distinct().Count() != s.Channels.Length ||
                node.Inputs.SingleOrDefault(p => p.Key == "records")?.Type is not { Kind:OutputKind.Table } table ||
                s.Channels.Any(c => !table.Field(c).Type.Trace) || node.Stations != Stations ||
                node.Outputs is not [{Key:"result", Type.Kind:OutputKind.Record}])
                throw new InvalidDataException("检测项目、条款、记录接口或检查单无效 " + s.Node);
            foreach (var form in s.Forms)
            {
                if (form == null || !OutputType.Id(form.Key) || !forms.Add(form.Key) || !Title(form.Title) ||
                    !Title(form.Hint,2048) || form.Fields is not { Length:>=1 and <=128 } ||
                    form.Fields.Any(f => f == null || !Title(f.Title) || f.Unit == null || f.Unit.Length > 64 ||
                        !double.IsFinite(f.Minimum) || !double.IsFinite(f.Maximum) || f.Minimum > f.Maximum ||
                        f.Limit is { } limit && (!Title(limit.Name) || !Title(limit.Rule) || !double.IsFinite(limit.Lower)) ||
                        f.Choices is { } choices && (choices.Length is <1 or >256 || choices.Any(x => !Title(x)))))
                    throw new InvalidDataException($"专项表单无效 {s.Node} / {form?.Key}");
            }
        }
    }
}
