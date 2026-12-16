using System.Security.Cryptography;
using System.Text.Json;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed record DeliveryReceipt(RunKey Key, string ResultHash, string PackageHash);
public sealed record DeliveredLoad(double ResistanceOhms, string Mode);
public sealed record DeliveryPayload(RunKey Key, bool Simulation, string Serial, string Station, string Plan, int Version,
    string PlanHash, TestVerdict Verdict, DateTimeOffset Finished, Guid? RetestGroup, double? RmsV, double? MaximumV,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    MeasurementResult[]? Measurements = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DeliveredLoad? Load = null);

// A local spool/receiver pair. The two steps never call Submit and never open a network connection.
public sealed class LocalDelivery(string storage)
{
    private string Folder(RunKey key) => Path.Combine(storage, "delivery", key.Batch.ToString("N"), key.Run.ToString("N"));
    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void WriteOnce<T>(string path, T data)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
        if (File.Exists(path))
        {
            if (!File.ReadAllBytes(path).SequenceEqual(bytes)) throw new InvalidDataException("交付记录不一致，保留原文件供复核。");
            return;
        }
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        File.Move(temp, path);
    }

    public async Task<DeliveryReceipt> DeliverAsync(RunKey key, CancellationToken token = default)
    {
        var payload = await PrepareAsync(key, token);
        return Confirm(payload);
    }

    public async Task<DeliveryReceipt> PrepareAsync(RunKey key, CancellationToken token = default)
    {
        string path = Folder(key);
        string dataPath = Path.Combine(storage, key.Batch.ToString("N"), "data");
        if (!File.Exists(Path.Combine(dataPath, "store.id"))) throw new InvalidDataException("找不到源记录。");
        await using var data = new TestDataStore(dataPath);
        var result = TestHistory.Open(data, key.Run);
        if (!result.Simulation || result.Purpose != TestRunPurpose.Simulation ||
            result.State != TestRunState.Completed || result.Verdict is not (TestVerdict.Pass or TestVerdict.Fail) ||
            !result.EvidenceComplete || !new TestReportService(data).Jobs(key.Run).Any(TestReports.VerifyDelivery))
            throw new InvalidDataException("仅允许完整、报告已核验的模拟测试记录。");
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(path);
        var json = Path.Combine(path, "result.json");
        var package = Path.Combine(path, "evidence.zip");
        Scripts.ScriptBench.VerifySource(Path.Combine(storage, key.Batch.ToString("N")), result);
        var measurements = result.PlanId is "script-bench" or Visual.VisualRun.PlanId ? Scripts.ScriptBench.Measurements(result) : Metric.Results(result).ToArray();
        var load = result.Steps.FirstOrDefault(s => s.Invocation.StepPath == "main/load");
        WriteOnce(json, new DeliveryPayload(key, true, result.DutId, result.StationId, result.PlanId,
            result.PlanVersion, result.PlanHash, result.Verdict, result.FinishedAt, result.RetestGroupId,
            result.Outputs.GetValueOrDefault("rms")?.Number, result.Inputs.GetValueOrDefault("maximumRms")?.Number,
            measurements.Length == 0 ? null : measurements,
            load == null ? null : new(load.Inputs["resistance"].Number, load.Outputs["mode"].Text!)));
        if (!File.Exists(package)) await TestDataPackage.ExportAsync(data, key.Run, package, cancellationToken: token);
        using var reopened = TestDataPackage.Open(package);
        var manifest = reopened.Manifest;
        if (manifest.StationRunId != key.Run || !manifest.AllRunArtifactsSelected || manifest.Unavailable.Count > 0 ||
            !manifest.EventsComplete || manifest.ExternalDependencies.Count > 0)
            throw new InvalidDataException("数据包不完整，不确认交付。");
        var receipt = new DeliveryReceipt(key, Hash(json), Hash(package));
        WriteOnce(Path.Combine(path, "prepared.json"), receipt);
        return receipt;
    }

    public DeliveryReceipt Confirm(DeliveryReceipt prepared)
    {
        var path = Folder(prepared.Key);
        var actual = new DeliveryReceipt(prepared.Key, Hash(Path.Combine(path, "result.json")), Hash(Path.Combine(path, "evidence.zip")));
        if (actual != prepared || JsonSerializer.Deserialize<DeliveryReceipt>(File.ReadAllBytes(Path.Combine(path, "prepared.json"))) != actual)
            throw new InvalidDataException("交付摘要不一致。");
        WriteOnce(Path.Combine(path, "received.json"), actual);
        return actual;
    }
}

public sealed record QualitySummary(int Total, int Passed, int Failed, int Review, int First, int FirstPassed, int Excluded)
{
    public static QualitySummary From(IEnumerable<RunSummary> source)
    {
        var all = source.ToArray();
        var runs = all.Where(r => r.Purpose == TestRunPurpose.Simulation && r.Simulation).ToArray();
        static bool Pass(RunSummary r) => r.Complete && r.State == TestRunState.Completed && r.Verdict == TestVerdict.Pass;
        var first = runs.GroupBy(r => (Serial: r.Serial.ToUpperInvariant(), Group: r.RetestGroup ?? r.Key.Run))
            .Select(group => group.OrderBy(r => r.Start).ThenBy(r => r.Key.Run).First()).ToArray();
        int passes = runs.Count(Pass);
        int fails = runs.Count(r => r.Complete && r.State == TestRunState.Completed && r.Verdict == TestVerdict.Fail);
        return new(runs.Length, passes, fails, runs.Length - passes - fails, first.Length, first.Count(Pass), all.Length - runs.Length);
    }
}
