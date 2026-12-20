using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ate.DataFiles;

// One namespace across Studio and Runner roots for the same local account.
// The handle is held throughout the write. Stale leases can be discarded only
// after the OS grants exclusive access. Already written bytes remain charged
// against free space, so retaining the full lease is conservative.
internal sealed class StorageBudget : IDisposable
{
    private readonly FileStream _lease;
    private StorageBudget(FileStream lease) => _lease = lease;
    private const long MiB = 1L << 20;
    internal static StorageBudget Original(string directory, int stations, CancellationToken token)
    {
        if (stations is < 1 or > 256) throw new InvalidDataException("无法确定运行存储上限。");
        // One 1 GiB store plus safety journal, frozen source and receipts.
        // Each station also has three report files and a template/metadata allowance.
        return Reserve(directory, (1280L + 80L*stations)*MiB, token);
    }

    internal static StorageBudget Copy(string directory, CancellationToken token) =>
        Reserve(directory, DataContainer.MaxFile + 16*MiB, token);

    internal static StorageBudget Reserve(string directory, long bytes, CancellationToken token)
    {
        string path = RunnerPaths.Canonical(directory) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var drive = DriveInfo.GetDrives().Where(d => path.StartsWith(d.Name,comparison))
            .OrderByDescending(d => d.Name.Length).FirstOrDefault();
        if (drive == null || !drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new IOException("无法确认结果卷的可写空间。");
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(drive.Name)));
        string ledger = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Ate.Net","volume-reservations",key);
        Directory.CreateDirectory(ledger);
        using var gate = new Mutex(false,"ate-volume-"+key);
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try { if (gate.WaitOne(100)) break; }
                catch (AbandonedMutexException) { break; }
            }
            try
            {
                long free = drive.AvailableFreeSpace;
                foreach (string file in Directory.EnumerateFiles(ledger,"*.lease"))
                {
                    string[] parts = Path.GetFileName(file).Split('.');
                    if (parts.Length != 3 || !Guid.TryParseExact(parts[0],"N",out _) ||
                        !long.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out long pending) || pending <= 0)
                        throw new InvalidDataException("卷预留记录异常。");
                    try
                    {
                        using (new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) { }
                        File.Delete(file);
                    }
                    catch (FileNotFoundException) { }
                    catch (IOException) { free = checked(free-pending); }
                }
                if (bytes <= 0 || free < bytes) throw new IOException("扣除原始证据和在写文件预留后，可用空间不足。");
                string name = Guid.NewGuid().ToString("N")+"."+bytes.ToString(CultureInfo.InvariantCulture)+".lease";
                return new(new FileStream(Path.Combine(ledger,name),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None));
            }
            finally { gate.ReleaseMutex(); }
        }
    }

    public void Dispose()
    {
        _lease.Dispose();
        try { File.Delete(_lease.Name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
