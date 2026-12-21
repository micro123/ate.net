using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ate;

// The receiver must deduplicate the key even if its acknowledgement was lost.
public interface IResultDestination
{
    string Identity { get; }
    Task AcceptAsync(string key, ArchivedRun result, CancellationToken cancellation);
}

public sealed record ResultDeliveryReceipt(string Key, RunKey Run, string Destination, DateTimeOffset Delivered);

public sealed class ResultDelivery(string storage)
{
    public async Task<ResultDeliveryReceipt> SendAsync(RunKey run,IResultDestination destination,
        CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        var identity=destination.Identity;
        if(string.IsNullOrWhiteSpace(identity) || identity.Length>256 || identity.Any(char.IsControl))
            throw new ArgumentException("需要稳定的交付目标标识");
        var archive=await new RunArchive(storage).ReadAsync(run).ConfigureAwait(false);
        if(!archive.IntegrityVerified || archive.Run.StationRunId!=run.Run)
            throw new InvalidDataException("请先核验完整的运行记录");
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{run.Batch:N}/{run.Run:N}/{identity}")));
        var directory=Path.Combine(storage,".delivery");
        Directory.CreateDirectory(directory);
        var file=Path.Combine(directory,key+".json");
        using var gate=File.Open(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if(File.Exists(file))
        {
            if(new FileInfo(file).Length>8192) throw new InvalidDataException("交付凭据过大");
            var receipt=JsonSerializer.Deserialize<ResultDeliveryReceipt>(File.ReadAllBytes(file),RunPackage.Strict);
            if(receipt==null || receipt.Key!=key || receipt.Run!=run || receipt.Destination!=identity)
                throw new InvalidDataException("交付凭据不匹配");
            return receipt;
        }
        cancellation.ThrowIfCancellationRequested();
        await destination.AcceptAsync(key,archive,cancellation).ConfigureAwait(false);
        var delivered=new ResultDeliveryReceipt(key,run,identity,DateTimeOffset.UtcNow);
        Commit(file,JsonSerializer.SerializeToUtf8Bytes(delivered));
        return delivered;
    }

    internal static void Commit(string path,byte[] bytes)
    {
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=File.Open(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            File.Move(tmp,path);
        }
        finally { File.Delete(tmp); }
    }
}

public sealed class JsonDestination(string folder) : IResultDestination
{
    private readonly string _root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    public string Identity=>"summary.v1/"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_root)));
    public Task AcceptAsync(string key,ArchivedRun result,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if(key is not {Length:64} || !key.All(char.IsAsciiHexDigitUpper)) throw new ArgumentException(nameof(key));
        Directory.CreateDirectory(_root);
        var file=Path.Combine(_root,key+".json");
        var run=result.Run;
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new { key,run.StationRunId,run.StationId,
            plan=PlanIdentity.Of(run),state=run.State.ToString(),verdict=run.Verdict.ToString(),run.EvidenceComplete });
        if(!File.Exists(file)) ResultDelivery.Commit(file,bytes);
        else if(new FileInfo(file).Length!=bytes.Length || !File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("目标文件与归档结论不一致");
        return Task.CompletedTask;
    }
}
