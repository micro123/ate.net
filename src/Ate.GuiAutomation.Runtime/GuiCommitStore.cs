using System.Text.Json;

namespace Ate.GuiAutomation.Runtime;

// A separately provisioned, append-only witness. A pending entry without its
// confirmation is deliberately not recoverable by replaying an older local log.
internal sealed class GuiCommitStore : IDisposable
{
    private sealed record Marker(int Version, Guid Enrollment, string Store, long Sequence,
        string Previous, string Stage, string Digest, bool Committed);
    private readonly FileStream _file;
    private readonly Guid _enrollment;
    private Marker? _latest;

    internal GuiCommitStore(string root, GuiTarget target, bool initialize, bool isolated)
    {
        _enrollment = target.EnrollmentId;
        string directory;
        if (isolated)
        {
            directory = Path.Combine(root,"fixture-commits");
            if (initialize) Directory.CreateDirectory(directory);
        }
        else
        {
            if (target.CommitDirectory is not { } configured || !Path.IsPathFullyQualified(configured) ||
                !target.IndependentStorageVerified)
                throw new InvalidOperationException("未登记独立提交存储，禁止 GUI 输入。");
            directory = RunnerPaths.Canonical(configured);
            string local = RunnerPaths.Canonical(root);
            var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
                .OrderByDescending(d => d.Name.Length).ToArray();
            string Volume(string path) => drives.FirstOrDefault(d =>
                Path.GetFullPath(path).StartsWith(d.Name, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))?.Name
                ?? throw new InvalidDataException("无法确认 GUI 提交存储卷。");
            if (Volume(directory) == Volume(local))
                throw new InvalidDataException("GUI 目标及独立提交记录必须分卷。");
        }
        GuiConfiguration.VerifyDirectory(directory);
        string path = Path.Combine(directory, $"{_enrollment:N}.commits");
        if (!initialize && (File.GetAttributes(path) & (FileAttributes.Directory|FileAttributes.Device|FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("GUI 独立提交存储无效。");
        _file = new(path, initialize ? FileMode.CreateNew : FileMode.Open, FileAccess.ReadWrite,
            FileShare.None, 4096, FileOptions.WriteThrough);
    }

    private const int Slot = 512;
    private Marker Read()
    {
        Span<byte> data = stackalloc byte[Slot];
        _file.ReadExactly(data);
        return GuiConfiguration.Decode<Marker>(data);
    }

    internal void Verify(GuiTargetRecord record, string digest)
    {
        if (_file.Length != checked(record.Sequence * 2 * Slot))
            throw new InvalidDataException("GUI 独立提交序号不匹配，保持隔离。");
        _file.Position = _file.Length - 2 * Slot;
        var expected = Make(record, digest, true);
        if (Read() != (expected with { Committed = false }) || Read() != expected)
            throw new InvalidDataException("GUI 最新提交不一致，保持隔离。");
        _latest = expected;
    }

    private Marker Make(GuiTargetRecord record,string digest,bool committed) =>
        new(1,_enrollment,record.StoreId,record.Sequence,record.Previous,record.Stage,digest,committed);

    internal void Write(GuiTargetRecord record, string digest, bool committed)
    {
        if (record.EnrollmentId != _enrollment || record.Sequence != (_latest?.Sequence ?? 0) + 1 ||
            record.Previous != (_latest?.Digest ?? "") || _latest != null && record.StoreId != _latest.Store ||
            _file.Length != checked(((record.Sequence-1)*2 + (committed ? 1 : 0))*Slot))
            throw new InvalidDataException("GUI 提交基线不一致，保持隔离。");
        var marker = Make(record,digest,committed);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(marker, GuiConfiguration.Json);
        if (bytes.Length > Slot) throw new InvalidDataException("GUI 提交记录超出限制。");
        Span<byte> data = stackalloc byte[Slot];
        data.Fill(32);
        bytes.CopyTo(data);
        _file.Write(data);
        _file.Flush(true);
        if (committed) _latest = marker;
    }

    public void Dispose() => _file.Dispose();
}
