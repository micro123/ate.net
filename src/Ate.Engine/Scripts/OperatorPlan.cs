using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ate.Scripts;

// Declarative only. No UI code, file paths, or external callbacks in the operator layout.
public sealed record OperatorPlan(int Schema, string Caption, string Layout, string Order, string Prefix,
    bool Unique, ImmutableArray<string> Checks, bool Review, string StartLabel)
{
    public static OperatorPlan Default { get; } = new(1, "四工位仿真", "rows", "ABCD", "", false, [], false, "启动四工位");

    internal OperatorPlan ApplyPolicy(Components.InspectionCatalog catalog) => this with
    {
        Caption = Caption == Default.Caption ? catalog.Caption : Caption,
        StartLabel = StartLabel == Default.StartLabel ? catalog.StartLabel : StartLabel,
        Order = catalog.Stations == 1 ? "A" : Order, Layout = catalog.Stations == 1 ? "rows" : Layout
    };

    public OperatorPlan PcsLayout() => this with
    {
        Caption = Caption == Default.Caption ? "单台 PCS · 仿真与记录复算" : Caption,
        StartLabel = StartLabel == Default.StartLabel ? "开始复算" : StartLabel,
        Order = "A", Layout = "rows"
    };

    public void Validate()
    {
        static bool Label(string? s, int max) => !string.IsNullOrWhiteSpace(s) && s.Length <= max &&
            s.Trim() == s && !s.Any(char.IsControl);
        if (Schema != 1 || !Label(Caption, 32) || !Label(StartLabel, 10))
            throw new InvalidDataException("操作台版本、台头或启动键文字无效。");
        if (Layout is not ("rows" or "tiles") || Order == null || Order.Length != 4 || !Order.Order().SequenceEqual("ABCD"))
            throw new InvalidDataException("操作台布局或工位顺序无效，请各使用一次 A 至 D。");
        if (Prefix == null || Prefix.Length > 16 || Prefix.Any(c => !char.IsLetterOrDigit(c) && c is not '-' and not '_'))
            throw new InvalidDataException("编号前缀限 16 个字母、数字、下划线或短横线。");
        if (Checks.IsDefault || Checks.Length > 4 || Checks.Any(s => !Label(s, 48)) || Checks.Distinct().Count() != Checks.Length)
            throw new InvalidDataException("准备步骤最多四条，每条 1 至 48 个字符且不能重复。");
    }

    public void ValidateSerials(StationInput[] inputs)
    {
        RunData.Validate(inputs, Order == "A");
        if (inputs.Any(input => !input.Serial.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("每件序列号必须以 " + Prefix + " 开头。");
    }
}

internal sealed record OperatorAdmission(Guid Batch, DateTimeOffset Accepted, string Project, int Version,
    string Digest, StationInput[] Stations, string[] Confirmed)
{
    private sealed record Line(OperatorAdmission Entry, string Checksum);

    private string Checksum() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));

    // Independent stations may reach the same serial ledger simultaneously.
    private static readonly Lock Ledger = new();
    internal void Reserve(string storage)
    {
        lock (Ledger) ReserveOnce(storage);
    }

    private string LedgerPath(string storage)
    {
        string project = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Project.ToUpperInvariant())));
        return Path.Combine(storage, "admissions", project + ".jsonl");
    }

    // Recovery never appends, repairs or releases a reservation.
    internal bool IsReserved(string storage)
    {
        lock (Ledger)
        {
            string path = LedgerPath(storage);
            if (!File.Exists(path)) return false;
            using var file = File.OpenRead(path);
            return Inspect(file, reserving: false);
        }
    }

    private void ReserveOnce(string storage)
    {
        string path = LedgerPath(storage);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Inspect(file, reserving: true);
        file.Write(JsonSerializer.SerializeToUtf8Bytes(new Line(this, Checksum())));
        file.WriteByte((byte)'\n');
        file.Flush(true);
    }

    private bool Inspect(FileStream file, bool reserving)
    {
        bool matched = false;
        if (file.Length != 0)
        {
            file.Position = file.Length - 1;
            if (file.ReadByte() != '\n') throw new InvalidDataException("编号记录不完整，请复核。");
            file.Position = 0;
        }
        var incoming = Stations.Select(s => s.Serial).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var reader = new StreamReader(file, new UTF8Encoding(false, true), leaveOpen:true);
        while (reader.ReadLine() is { } text)
        {
            if (JsonSerializer.Deserialize<Line>(text) is not { Entry: { } entry } row ||
                row.Checksum != entry.Checksum() || !StringComparer.OrdinalIgnoreCase.Equals(Project, entry.Project))
                throw new InvalidDataException("编号记录损坏，请复核。");
            if (!reserving && entry.Batch == Batch)
            {
                if (matched || row.Checksum != Checksum()) throw new InvalidDataException("占号记录与原批次冲突。");
                matched = true;
            }
            if (reserving && entry.Stations.FirstOrDefault(p => incoming.Contains(p.Serial)) is { } previous)
                throw new ArgumentException($"序列号 {previous.Serial} 先前已接纳，请换件。");
        }
        return matched;
    }

    internal void Save(string folder) =>
        File.WriteAllBytes(Path.Combine(folder, "operation.json"), JsonSerializer.SerializeToUtf8Bytes(this));
}
