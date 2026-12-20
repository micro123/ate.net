using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Workflows;

// The client or engineer owns the original. No file access, source ingestion or executable
// payload is part of this contract. Even a supplied SHA-256 is an external assertion.
internal sealed record WorkflowSource(string Id, string Title, string Edition = "", string? Sha256 = null);
internal sealed record ClauseRef(string Source, string Clause, string Quote, int? Page = null);
internal sealed record TestRange(double Low, double High, string Unit, string Basis = "source");
internal sealed record TestRequirement(string Id, string Title, ClauseRef[] Sources, string Method,
    string Conditions, string Criterion, TestRange? Range = null, string Missing = "",
    Dictionary<string,string>? Fields = null, bool RecordOnly = false);
internal sealed record PlanStep(string Id, string Action, string Title, string Parent = "", string Input = "",
    string InputB = "", double? Value = null, string Unit = "", double[]? Points = null,
    string Rule = "", double? Low = null, double? High = null, string Note = "");
internal sealed record TestFlow(string Id, string Title, string[] Requirements, PlanStep[] Steps,
    string Group = "", string Missing = "", Dictionary<string,string>? Fields = null);
internal enum ReviewStatus { Pending, Approved, Rejected, Outdated }
internal enum ProjectLayout { Combined, Separate, ByGroup }
internal sealed record Reviewed<T>(T Draft, int Revision, string Author, ReviewStatus Status = ReviewStatus.Pending, string Note = "");
internal sealed record WorkflowEvent(long Revision, DateTimeOffset At, string Actor, string Action, string Item,
    string Digest, string Note);
internal sealed record GenerationReview(long RequestedRevision, ProjectLayout Layout, bool Accepted, string[] Digests);
internal sealed record WorkflowBook(Guid Id, string Name, long Revision, WorkflowTemplate Template, WorkflowSource[] Sources,
    Reviewed<TestRequirement>[] Requirements, Reviewed<TestFlow>[] Flows, string[] SignedGates, WorkflowEvent[] History,
    GenerationReview? Generation = null);

internal static class WorkflowJson
{
    internal static readonly JsonSerializerOptions Json = new(RunPackage.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        MaxDepth = 24,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(allowIntegerValues:false) }
    };
    internal static readonly JsonSerializerOptions Pretty = new(Json)
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    internal static T From<T>(ReadOnlySpan<byte> bytes) =>
        JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("工作流内容为空");
    internal static T Parse<T>(string json) => From<T>(Encoding.UTF8.GetBytes(json));
    internal static string Describe<T>(T value) => JsonSerializer.Serialize(value, Pretty);
    internal static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);
    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static string Digest<T>(T value) => Hash(Bytes(value));

    internal static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }
    internal static void Text(string? value, int max, string field, bool optional = false, bool lines = false)
    {
        Require(value != null && value.Length <= max && (optional || !string.IsNullOrWhiteSpace(value)) &&
            !value.Any(c => (char.IsControl(c) && !(lines && c is '\n' or '\t' or '\r')) ||
                char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.ParagraphSeparator or UnicodeCategory.LineSeparator),
            $"{field}无效，最多 {max} 字");
    }
    internal static void Key(string? value, string field = "编号", bool optional = false) =>
        Require(value != null && (optional || value.Length > 0) && value.Length <= 20 &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'), $"{field}限 1 到 20 个英文字母、数字或下划线");

    internal static void Unique<T>(T[] values, int min, int max, Func<T,string> id, string label)
    {
        Require(values != null && values.Length >= min && values.Length <= max &&
            values.All(v => v != null) && values.DistinctBy(id,StringComparer.OrdinalIgnoreCase).Count() == values.Length,
            $"{label}应有 {min} 至 {max} 项，编号不能重复");
        foreach (var item in values!) Key(id(item),label);
    }
}
