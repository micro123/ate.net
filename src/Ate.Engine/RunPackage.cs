using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ate.Scripts;

namespace Ate;

// Self-contained snapshot. Reading a package never evaluates JavaScript.
public sealed class RunPackage
{
    internal const string Format = "ATE.NET/Simulation/1";
    internal sealed record Envelope(string Format, ScriptRelease Release, string Checksum);
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 12
    };
    public ScriptRelease Release { get; }
    public OperatorPlan Operation { get; }
    private readonly bool _designed;
    private RunPackage(ScriptRelease release, OperatorPlan? plan)
    {
        Release = release;
        _designed = plan != null;
        Operation = plan ?? OperatorPlan.Default;
    }

    internal static string Checksum(ScriptRelease release) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Format, Release = release })));

    public static RunPackage Open(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > 5_000_000) throw new InvalidDataException("运行包大小无效。");
        var file = JsonSerializer.Deserialize<Envelope>(stream, Strict);
        if (file?.Format != Format) throw new InvalidDataException("运行包格式或版本不受支持。");
        var r = file.Release;
        if (r is not { Name: not null, Version: > 0, Source: { Driver: not null, Items: not null, Flow: not null } } ||
            r.Digest != r.Source.Digest() || file.Checksum != Checksum(r))
            throw new InvalidDataException("运行包内容或摘要不一致。");
        ScriptRelease.ValidName(r.Name);
        r.Source.CheckSize();
        var plan = r.Source.Lab == null ? null : LabPlan.Parse(r.Source.Lab);
        if (r.Source.Extras != null) _ = new ModuleGraph(r.Source);
        return new(r, plan?.Operator);
    }

    public Task<BatchResult> RunAsync(string storage, StationInput[] inputs, CancellationToken token,
        Action<SimpleSharp.TestEngine.TestRunResult>? completed = null, IReadOnlyList<string>? confirmed = null)
    {
        var snapshot = inputs.ToArray();
        Operation.ValidateSerials(snapshot);
        var checks = confirmed?.ToArray() ?? [];
        if (!checks.SequenceEqual(Operation.Checks))
            throw new InvalidOperationException("必须按操作台流程逐项确认后再启动。");
        token.ThrowIfCancellationRequested();
        OperatorAdmission? admission = null;
        if (_designed)
        {
            admission = new(Guid.NewGuid(), DateTimeOffset.UtcNow, Release.Name, Release.Version, Release.Digest, snapshot, checks);
            if (Operation.Unique) admission.Reserve(storage);
        }
        return ScriptBench.ExecuteAsync(storage, Release.Source, snapshot, Release, token,
            completed ?? (_ => { }), Release.Name, admission: admission);
    }
}
