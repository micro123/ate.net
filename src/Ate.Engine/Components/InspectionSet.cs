using System.Security.Cryptography;
using System.Text.Json;
using Ate.Outputs;
using Ate.Visual;

namespace Ate.Components;

public sealed record InspectionCase(string Clause,string Row,JsonElement Settings);
public sealed record InspectionReading(string Form,string Location,string Reference,double[] Values);
public sealed record InspectionFile(string Name,byte[] Content,string Hash);
public sealed record InspectionEvidence(string Key,string Decision,string Observation,string Reference,
    string Inspector,string Reviewer,DateOnly Date,string Scope,double? Reading,string Unit,InspectionFile? File,string Rules);
public sealed record InspectionScope(string Clause,string Table,string Basis,string Rules,JsonElement Expected);

// Ordered arrays preserve the exact authoring order, including interleaved clauses. Samples are only in RecordSet.
public sealed record InspectionSet(string Package,string Serial,JsonElement Settings,InspectionCase[] Conditions,
    InspectionReading[] Readings,InspectionEvidence[] Evidence,InspectionScope[] Scopes,string Digest)
{
    internal LockedLibrary Library(VisualProject project) =>
        project.Libraries?.SingleOrDefault(l => l.Pin.Id == Package && l.Content.Catalog != null)
        ?? throw new InvalidDataException("检测方案缺少目录 " + Package);

    internal string Fingerprint()
    {
        var basis = this with
        {
            Digest="",Evidence=Evidence.Select(e => e.File is { } file ? e with { File=file with { Content=[] } } : e).ToArray()
        };
        return Convert.ToHexString(SHA256.HashData(LibraryFile.Encode(basis)));
    }

    internal void Validate(VisualProject project)
    {
        if (!LibraryFile.Name(Package) || project.Pcs != null || Settings.ValueKind != JsonValueKind.Object ||
            Serial == null || Serial.Length > 48 || Serial.Trim() != Serial || Serial.Any(char.IsControl) ||
            Conditions is not { Length:<=1024 } || Conditions.Any(c => c == null || !OutputType.Id(c.Row) ||
                c.Settings.ValueKind != JsonValueKind.Object) || Conditions.DistinctBy(c => c.Row).Count() != Conditions.Length ||
            Readings is not { Length:<=4096 } || Evidence is not { Length:<=256 } ||
            Scopes is not { Length:>=1 and <=128 } || Scopes.Any(s => s == null || !OutputType.Id(s.Table) ||
                !SignalRecord.Hash(s.Basis) || !SignalRecord.Hash(s.Rules) || s.Expected.ValueKind != JsonValueKind.Array ||
                s.Expected.GetArrayLength() > 1024) || Scopes.DistinctBy(s => s.Table).Count() != Scopes.Length ||
            Scopes.DistinctBy(s => s.Clause).Count() != Scopes.Length)
            throw new InvalidDataException("检测记录的结构、条款范围或工况键无效");
        var library = Library(project).Content;
        var catalog = library.Catalog!;
        var clauses = catalog.Sections.ToDictionary(s => library.Nodes.Single(n => n.Key == s.Node).Clause);
        if (clauses.Count != Scopes.Length || Conditions.Any(c => c.Clause == null || !clauses.ContainsKey(c.Clause)))
            throw new InvalidDataException("检测项目与目录范围不一致");
        var tables = (project.Tables ?? []).ToDictionary(t => t.Key);
        foreach (var scope in Scopes)
        {
            if (scope.Clause == null || !clauses.TryGetValue(scope.Clause,out var entry) ||
                !tables.TryGetValue(scope.Table,out var table) || table.Scope != scope.Basis ||
                !table.Rows.Items.Select(row => row.Fields[table.Type.RowKey!].Text)
                    .SequenceEqual(Conditions.Where(c => c.Clause == scope.Clause).Select(c => c.Row)))
                throw new InvalidDataException("检测项目缺少对应的记录表或范围变化 " + scope.Clause);
            var node = library.Nodes.Single(n => n.Key == entry.Node);
            if (Rules(node,entry) != scope.Rules || !ComponentRules.SameType(node.Inputs.Single(p => p.Key == "records").Type,table.Type))
                throw new InvalidDataException($"项目 {scope.Clause} 的算法、接口或判据有变化，请重新评估证据适用性");
        }
        var checks = clauses.Values.SelectMany(c => c.Checks).Select(c => c.Key).ToHashSet();
        long total = 0;
        foreach (var evidence in Evidence)
        {
            if (evidence == null || !checks.Remove(evidence.Key) || !SignalRecord.Hash(evidence.Scope) || !SignalRecord.Hash(evidence.Rules))
                throw new InvalidDataException("检查记录无效或重复");
            if (evidence.File is not { } f) continue;
            if (f.Content is not { Length:>=1 and <=8_000_000 } ||
                f.Hash != Convert.ToHexString(SHA256.HashData(f.Content)) || (total += f.Content.Length) > 24_000_000)
                throw new InvalidDataException("检查附件完整性或规模无效");
        }
        var forms = clauses.Values.SelectMany(c => c.Forms).ToDictionary(f => f.Key);
        foreach (var row in Readings)
        {
            if (row?.Form == null || !forms.TryGetValue(row.Form,out var form) || row.Values?.Length != form.Fields.Length)
                throw new InvalidDataException("专项测点与表单不匹配");
            for (int i=0;i<row.Values.Length;i++)
            {
                double value = row.Values[i];
                var field = form.Fields[i];
                if (!double.IsFinite(value) || value < field.Minimum || value > field.Maximum || field.Integer && !double.IsInteger(value))
                    throw new InvalidDataException($"{row.Location} / {field.Title} 超出范围");
            }
        }
        if (Fingerprint() != Digest) throw new InvalidDataException("检测参数、记录或证据已变化，请重新冻结输入");
        InspectionFormats.Resolve(catalog.Format).Validate(project);
    }

    // The legacy-compatible serializer skips read-only properties, including those on anonymous objects.
    // Use explicit persisted fields so an algorithm or rule change cannot retain its previous approval.
    private sealed record RuleStamp(string Clause,ConditionProgram? Conditions,bool Checklist,Formula[] Steps,
        ManagedCall? Managed,Inlet[] Inputs,Outlet[] Outputs,InspectionSection Section);

    internal static string Rules(ComponentDefinition node,InspectionSection section) =>
        Convert.ToHexString(SHA256.HashData(LibraryFile.Encode(new RuleStamp(
            node.Clause,node.Conditions,node.Checklist,node.Steps,node.Managed,node.Inputs,node.Outputs,section))));

    internal static InspectionScope? Binding(VisualProject project,Block block)
    {
        if (block.Component is not { } call) return null;
        var lib = project.Libraries!.Single(l => l.Pin.Id == call.Package).Content;
        if (lib.Catalog?.Sections.Any(s => s.Node == call.Node) != true) return null;
        var item = lib.Nodes.Single(n => n.Key == call.Node);
        var scope = project.Inspections?.Scopes.SingleOrDefault(s => s.Clause == item.Clause);
        if (project.Inspections?.Package != lib.Id || scope == null ||
            call.Inputs.SingleOrDefault(i => i.Key == "records")?.Table != scope.Table)
            throw new InvalidDataException($"{block.Title} ({block.Id}) / {lib.Id} / {item.Clause} 请绑定本项目的检测方案和工况");
        return scope;
    }
}
