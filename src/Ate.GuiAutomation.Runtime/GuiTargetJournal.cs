using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using SimpleSharp.TestEngine;

namespace Ate.GuiAutomation.Runtime;

internal sealed record GuiAdmission(Guid Batch, string Serial, GuiTarget Target, byte[] Package, GuiApproval Approval);
internal sealed record GuiAttachment(string Application, uint ProcessId, uint Backend, ulong Generation, ulong WindowId);
internal sealed record GuiCompletion(TestRunState State, TestVerdict Verdict, bool EvidenceComplete)
{
    public bool CompleteCalls { get; init; }
    public bool DeliveredComplete { get; init; }
    public int ExitCode { get; init; }
    public string[] IncompleteCalls { get; init; } = [];
}
internal sealed record GuiPreview(Guid Id, string TargetDigest, DateTimeOffset Expires, string Purpose,
    GuiAttachment? Session = null, bool Retired = false);
internal sealed record GuiTargetRecord(long Sequence, string Previous, Guid EnrollmentId, string StoreId, string Stage,
    Guid Batch, Guid? Run, GuiAdmission? Admission, GuiAttachment? Attachment, GuiCompletion? Completion)
{
    public GuiPreview? Preview { get; init; }
}

// The exclusive handle covers the entire operation. Append and flush a complete record before releasing any action.
internal sealed class GuiTargetJournal : IDisposable
{
    private const int RecordLimit = 4 * 1024 * 1024;
    private readonly FileStream _file;
    private readonly GuiCommitStore _commits;
    private string _digest = "";
    private bool _writeFailed;
    private GuiTargetRecord? _record;

    internal GuiTargetRecord Current => _record ?? throw new InvalidDataException("GUI 目标台账为空，保持隔离。");
    internal GuiAdmission? Admission { get; private set; }
    internal string Root { get; }
    internal string Store => Path.Combine(Root, "store");

    internal GuiTargetJournal(string root, GuiTarget target, bool initialize = false, bool isolated = false)
    {
        var state = Path.Combine(root, "state");
        GuiConfiguration.VerifyDirectory(state);
        Root = Path.Combine(state, target.Id);
        if (initialize) Directory.CreateDirectory(Root);
        GuiConfiguration.VerifyDirectory(Root);
        var path = Path.Combine(Root, "target.log");
        if (!initialize && (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("GUI 目标台账文件类型无效。");
        _file = new(path, initialize ? FileMode.CreateNew : FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            _commits = new(root, target, initialize, isolated);
            if (initialize) return;
            ReadAll(target.EnrollmentId);
            if (target.StoreId != Current.StoreId) throw new InvalidDataException("GUI 目标数据身份与台账不符，保持隔离。");
            _commits.Verify(Current,_digest);
            VerifyStore();
        }
        catch { _commits?.Dispose(); _file.Dispose(); throw; }
    }

    internal void Initialize(Guid enrollment)
    {
        if (_record != null || Directory.Exists(Store)) throw new InvalidOperationException("GUI 目标已经初始化。");
        // An interrupted provisioning leaves the newly created log incomplete, which requires inspection.
        using var data = new StoreProvision(Store);
        Append(new(1, "", enrollment, data.Identity, "Clean", Guid.Empty, null, null, null, null));
    }

    private sealed class StoreProvision : IDisposable
    {
        private readonly TestDataStore _data;
        internal string Identity { get; }
        internal StoreProvision(string store)
        {
            _data = new(store);
            try { Identity = ReadStoreId(store); }
            catch { Dispose(); throw; }
        }
        public void Dispose() => _data.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static string ReadStoreId(string store)
    {
        GuiConfiguration.VerifyDirectory(store);
        var marker = Path.Combine(store, "store.id");
        if ((File.GetAttributes(marker) & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("GUI 数据标识无效。");
        using var file = File.OpenRead(marker);
        Span<byte> bytes = stackalloc byte[32];
        file.ReadExactly(bytes);
        string id = System.Text.Encoding.ASCII.GetString(bytes);
        if (file.ReadByte() != -1 || !Guid.TryParseExact(id, "N", out var parsed) || parsed == Guid.Empty)
            throw new InvalidDataException("GUI 数据标识无效。");
        return id;
    }

    private void VerifyStore()
    {
        if (Current.StoreId != ReadStoreId(Store)) throw new InvalidDataException("GUI 数据存储标识与台账不符，保持隔离。");
        GuiConfiguration.VerifyDirectory(Path.Combine(Store, "content"));
        GuiConfiguration.VerifyDirectory(Path.Combine(Store, "journals"));
        if (Current.Run != null && !File.Exists(Path.Combine(Store, "index.json"))) throw new InvalidDataException("GUI 数据索引缺失，保持隔离。");
    }

    internal void Begin(GuiAdmission admission)
    {
        if (Current.Stage != "Clean") throw new InvalidOperationException("GUI 目标存在未决运行，请先复核。");
        Advance("Pending", admission.Batch, null, admission, null, null);
    }

    // A preview has its own identity and never replaces the last execution receipt.
    internal void BeginPreview(GuiPreview preview) => PreviewStep("PreviewPending",preview);
    internal void AttachPreview(GuiAttachment attachment) =>
        PreviewStep("PreviewAttached",Current.Preview! with { Session = attachment });
    internal void EndPreview() => PreviewStep("Clean",Current.Preview! with { Retired = true });
    internal void HoldPreview() => PreviewStep("PreviewHold",Current.Preview!);
    private void PreviewStep(string stage,GuiPreview preview) =>
        Append(Current with { Sequence=checked(Current.Sequence+1), Previous=_digest, Stage=stage, Admission=null, Preview=preview });

    internal void Associate(Guid run) => Advance("Ticket", Current.Batch, run, null, null, null);
    internal void Connecting() => Advance("Connecting", Current.Batch, Current.Run, null, null, null);
    internal void Attached(GuiAttachment identity) => Advance("Attached", Current.Batch, Current.Run, null, identity, null);
    internal void Hold() => Advance("Hold", Current.Batch, Current.Run, null, Current.Attachment, null);
    internal void Complete(GuiCompletion completion) => Advance("Clean", Current.Batch, Current.Run, null, Current.Attachment, completion);

    private void Advance(string stage, Guid batch, Guid? run, GuiAdmission? admission, GuiAttachment? attachment, GuiCompletion? completion) =>
        Append(new(checked(Current.Sequence + 1), _digest, Current.EnrollmentId, Current.StoreId, stage, batch, run, admission, attachment, completion));

    private void Append(GuiTargetRecord record)
    {
        if (_writeFailed) throw new IOException("GUI 目标账本写入状态未知。");
        Validate(record, record.EnrollmentId);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record, GuiConfiguration.Json);
        if (bytes.Length > RecordLimit) throw new InvalidDataException("GUI 接纳记录过大。");
        var digest = SHA256.HashData(bytes);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        try
        {
            string hash = Convert.ToHexString(digest);
            _commits.Write(record, hash, false);
            _file.Write(length);
            _file.Write(bytes);
            _file.Write(digest);
            _file.Flush(flushToDisk: true);
            _commits.Write(record, hash, true);
        }
        catch { _writeFailed = true; throw; }
        Apply(record, digest);
    }

    private void ReadAll(Guid enrollment)
    {
        Span<byte> length = stackalloc byte[4];
        Span<byte> digest = stackalloc byte[32];
        while (_file.Position < _file.Length)
        {
            _file.ReadExactly(length);
            int size = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (size is < 1 or > RecordLimit) throw new InvalidDataException("GUI 账本记录大小无效，保持隔离。");
            var bytes = new byte[size];
            _file.ReadExactly(bytes);
            _file.ReadExactly(digest);
            if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(digest)) throw new InvalidDataException("GUI 账本校验失败，保持隔离。");
            var record = GuiConfiguration.Decode<GuiTargetRecord>(bytes);
            Validate(record, enrollment);
            Apply(record, digest);
        }
    }

    private void Apply(GuiTargetRecord next, ReadOnlySpan<byte> digest)
    {
        _record = next;
        _digest = Convert.ToHexString(digest);
        if (next.Admission != null) Admission = next.Admission;
    }

    private void Validate(GuiTargetRecord next, Guid enrollment)
    {
        var prior = _record;
        var valid = next.Sequence == (prior?.Sequence ?? 0) + 1 && next.Previous == _digest && next.EnrollmentId == enrollment &&
            (prior == null || prior.StoreId == next.StoreId);
        if (next.Preview is { } preview)
        {
            valid &= prior != null && next.Admission == null && prior.Batch == next.Batch && prior.Run == next.Run &&
                prior.Attachment == next.Attachment && JsonSerializer.Serialize(prior.Completion,GuiConfiguration.Json) ==
                    JsonSerializer.Serialize(next.Completion,GuiConfiguration.Json) &&
                (prior.Stage,next.Stage) switch
                {
                    ("Clean","PreviewPending") => preview.Id != Guid.Empty && preview.TargetDigest.Length == 64 &&
                        preview.Purpose == "Inspect" && preview.Session == null && !preview.Retired,
                    ("PreviewPending","PreviewAttached") => preview.Session is { Generation:>0, WindowId:>0 } &&
                        preview with { Session=null } == prior.Preview,
                    ("PreviewAttached","Clean") => preview.Retired && preview with { Retired=false } == prior.Preview,
                    ("PreviewPending" or "PreviewAttached","PreviewHold") => preview == prior.Preview,
                    _ => false
                };
        }
        else valid &= (prior?.Stage, next.Stage) switch
        {
            (null, "Clean") => next.Batch == Guid.Empty && next.Run == null && next.Admission == null && next.Completion == null,
            ("Clean", "Pending") => next.Batch != Guid.Empty && next.Admission is { } admission && admission.Batch == next.Batch &&
                admission.Target.EnrollmentId == enrollment && next.Run == null && next.Attachment == null && next.Completion == null,
            ("Pending", "Ticket") => next.Run is { } run && run != Guid.Empty && StableOperation(),
            ("Ticket", "Connecting") => next.Run == prior.Run && StableOperation(),
            ("Connecting", "Attached") => next.Run == prior.Run && next.Attachment is { Generation: > 0, WindowId: > 0 } && StableOperation(),
            ("Pending" or "Ticket" or "Connecting" or "Attached", "Hold") => next.Run == prior.Run && StableOperation(),
            ("Ticket" or "Attached", "Clean") => next.Run == prior.Run && next.Completion != null && StableOperation(),
            _ => false
        };
        if (!valid) throw new InvalidDataException("GUI 账本状态或身份不连续，保持隔离。");

        bool StableOperation() => next.Batch == prior!.Batch && next.Admission == null;
    }

    public void Dispose()
    {
        try { _commits.Dispose(); }
        finally { _file.Dispose(); }
    }
}
