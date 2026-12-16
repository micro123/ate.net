using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

[JsonConverter(typeof(JsonStringEnumConverter<PcsDecision>))]
public enum PcsDecision { Pending, Pass, Fail, Excluded }

public sealed record PcsAttachment(string Name, byte[] Content, string Hash)
{
    private const int Maximum = 8_000_000;
    private static readonly string[] Extensions = [".pdf",".jpg",".jpeg",".png",".txt",".csv",".xlsx"];
    public static PcsAttachment Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > Maximum) throw new InvalidDataException("附件须非空且不超过 8 MB");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var file = new PcsAttachment(Path.GetFileName(path), bytes, Convert.ToHexString(SHA256.HashData(bytes)));
        file.Validate();
        return file;
    }

    internal void Validate()
    {
        if (!PcsSession.Valid(Name) || Name.IndexOfAny(['/', '\\', ':']) != -1 ||
            !Extensions.Contains(Path.GetExtension(Name), StringComparer.OrdinalIgnoreCase) ||
            Content is not { Length: >= 1 and <= Maximum } || Hash != Convert.ToHexString(SHA256.HashData(Content)))
            throw new InvalidDataException("附件格式、长度或 SHA-256 摘要无效");
    }

    public void Export(string file)
    {
        Validate();
        if (!Path.GetExtension(file).Equals(Path.GetExtension(Name), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("保留原有附件扩展名");
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        stream.Write(Content);
    }
}

public sealed record PcsEvidence(string CheckId, PcsDecision Decision, string Observation, string Reference,
    string Inspector, string Reviewer, DateOnly Date, string Scope)
{
    // These stamps live on the new inspection record, never on the schema-1 wire format.
    internal string? ApprovedRules { get; init; }
    internal string? CurrentRules { get; init; }
    internal bool Applies(string scope) => Scope == scope && ApprovedRules == CurrentRules;
    public PcsAttachment? Attachment { get; init; }
    public double? Reading { get; init; }
    public string Unit { get; init; } = "";
    public string Label => Decision switch
    {
        PcsDecision.Pass => "符合", PcsDecision.Fail => "不符合", PcsDecision.Excluded => "不适用", _ => "待复核"
    };

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(CheckId) || !Enum.IsDefined(Decision) ||
            !PcsSession.Valid(Observation, 768) || new[] { Reference,Inspector,Reviewer }.Any(s => !PcsSession.Valid(s)) ||
            !PcsSession.Valid(Unit, 24) || !double.IsFinite(Reading ?? 0) || Reading.HasValue == string.IsNullOrWhiteSpace(Unit) ||
            Scope is not { Length: 64 } || !Scope.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("请检查证据编号、复核内容、数值和单位");
        if (Decision != PcsDecision.Pending && (string.IsNullOrWhiteSpace(Inspector) || string.IsNullOrWhiteSpace(Observation) ||
            string.IsNullOrWhiteSpace(Reference) && Attachment == null))
            throw new InvalidDataException("结论需要检查人、实测说明和材料编号或附件");
        Attachment?.Validate();
    }
}

public sealed partial record PcsPlan
{
    private sealed record ReviewBasis(PcsPlan Basis, PcsCheck[] Checks, string Edition);
    public PcsEvidence[] Evidence { get; init; } = [];

    internal void ValidateEvidence()
    {
        if (Evidence is not { Length: <= 256 }) throw new InvalidDataException("检查记录超过上限");
        if (Evidence.Length == 0) return;
        var allowed = PcsCatalog.All.SelectMany(i => PcsCheck.For(i.Number)).Select(c => c.Id).ToHashSet();
        long size = 0;
        foreach (var e in Evidence)
        {
            if (e == null || !allowed.Remove(e.CheckId)) throw new InvalidDataException("检查子项重复或无效");
            e.Validate();
            size += e.Attachment?.Content.Length ?? 0;
        }
        if (size > 24_000_000) throw new InvalidDataException("工程附件合计最多 24 MB，可使用材料编号引用外部报告");
    }

    public string ReviewScope(int item)
    {
        var readings = MeasurementsFor(item).ToArray();
        var basis = this with
        {
            Evidence = [],
            Measurements = readings.Length == 0 ? null : readings,
            Cases = Cases.Where(c => c.Item == item).Select(c =>
                c.Capture == null ? c : c with { Capture = c.Capture with { Data = [] } }).ToArray()
        };
        var snapshot = new ReviewBasis(basis, PcsCheck.For(item), "34120-2023/34133-2023");
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot, VisualProject.Json)));
    }

    internal PcsFinding[] Review(PcsItem item, PcsFinding[] calculated, PcsCheck[]? checklist=null,
        Func<PcsMeasurement,IEnumerable<PcsFinding>>? readPoint=null)
    {
        var checks = checklist ?? PcsCheck.For(item.Number);
        var records = checks.Select(c => (Check: c, Entry: Evidence.FirstOrDefault(e => e.CheckId == c.Id))).ToArray();
        bool real = Cases.Any(c => c.Item == item.Number && c.Capture is { Source: not "仿真" });
        var readings = MeasurementsFor(item.Number).ToArray();
        if (!real && readings.Length == 0 && records.All(p => p.Entry == null)) return calculated;
        string scope = ReviewScope(item.Number);
        List<PcsFinding> manual = [];
        foreach (var (check, e) in records)
        {
            string title = check.Id + " " + check.Prompt;
            if (e == null) { manual.Add(Pending(title, "未填写检查记录")); continue; }
            if (!e.Applies(scope)) { manual.Add(Pending(title, "试验依据已变更，请重新复核")); continue; }
            if (Session.Date != null && e.Date < Session.Date) { manual.Add(Pending(title, "检查日期早于试验日期")); continue; }
            string rule = $"34120 §{check.Requirement} · {e.Label} · {e.Inspector} · {e.Reference}";
            var state = e.Decision switch
            {
                PcsDecision.Fail => TestVerdict.Fail,
                PcsDecision.Pass when !string.IsNullOrWhiteSpace(e.Reviewer) => TestVerdict.Pass,
                PcsDecision.Excluded when !string.IsNullOrWhiteSpace(e.Reviewer) => TestVerdict.NotEvaluated,
                _ => TestVerdict.Indeterminate
            };
            manual.Add(new(title, rule, state, e.Reading, e.Unit, e.Observation));
            if (e.Reading.HasValue) manual.Add(new(check.Id + " 观测", "人工记录", Text: e.Observation));
        }
        bool independent = item.Number is >= 4 and <= 9 || Preset(item.Number).Length == 0;
        var result = new List<PcsFinding>();
        bool confirmed = manual.All(r => r.Verdict is TestVerdict.Pass or TestVerdict.NotEvaluated)
            && manual.Any(r => r.Verdict == TestVerdict.Pass);
        PcsFinding Reviewed(PcsFinding row) => row.Reviewable && confirmed
            ? row with { Verdict = TestVerdict.NotEvaluated, Rule = "另见人工复核 · " + row.Rule } : row;
        if (!independent || Cases.Any(c => c.Item == item.Number)) result.AddRange(calculated.Select(Reviewed));
        foreach (var row in readings)
        {
            result.Add(new(row.Location + " · 专项报告", row.Spec.Label, Text:row.Reference));
            result.AddRange((readPoint?.Invoke(row) ?? row.Read(this)).Select(Reviewed));
        }
        if (manual.All(r => r.Verdict == TestVerdict.NotEvaluated))
            result.Add(Pending(item.Title, "检查子项均标为不适用，需复核项目范围"));
        result.AddRange(manual);
        if (LabIssues([item.Number]).FirstOrDefault() is { } issue) result.Add(Pending("4–6 试验条件", issue));
        return result.ToArray();
    }
}
