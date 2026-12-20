using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ate.Components;
using SimpleSharp.TestEngine;

namespace Ate.GuiAutomation.Runtime;

internal sealed record GuiTarget(string Id, Guid EnrollmentId, string? StoreId, string ControlHost, string Alias, string Application,
    string Endpoint, int PolicyVersion, bool ExclusiveControlVerified, bool DurableStorageVerified, bool AllowCapture,
    byte WindowKind, string? Title)
{
    public string? CommitDirectory { get; init; }
    public bool IndependentStorageVerified { get; init; }
}

internal sealed record GuiPackage(string Format, string ProjectId, string TargetAlias, byte[] Plan, string Id, int Version,
    string ContentId, int StepsVersion, string[] RequiredOperations);

internal sealed record GuiApproval(string PackageId, string ProjectId, string PlanId, int PlanVersion, string ContentId,
    int TargetPolicyVersion, int StepsVersion, Dictionary<string, string> Implementations)
{
    public string[] Targets { get; init; } = [];
}

internal static partial class GuiConfiguration
{
    internal const int PackageLimit = 2 * 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false, MaxDepth = 32
    };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();

    internal static bool IsIdentifier(string value) => Identifier().IsMatch(value);

    internal static GuiTarget Target(string root, string id)
    {
        if (!Identifier().IsMatch(id)) throw new ArgumentException("GUI 目标标识无效。");
        VerifyDirectory(root);
        var targets = Read<GuiTarget[]>(Path.Combine(root, "targets.json"), 1024 * 1024);
        if (targets.Length > 1024 || targets.Any(t => t == null || !Identifier().IsMatch(t.Id) ||
                t.EnrollmentId == Guid.Empty || t.StoreId != null && !Guid.TryParseExact(t.StoreId, "N", out _) ||
                t.PolicyVersion < 1 || !Identifier().IsMatch(t.Alias) ||
                string.IsNullOrWhiteSpace(t.Application) || string.IsNullOrWhiteSpace(t.Endpoint)) ||
            targets.Select(t => t.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Length ||
            targets.Select(t => t.EnrollmentId).Distinct().Count() != targets.Length ||
            targets.Select(t => CanonicalEndpoint(t.Endpoint)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Length)
            throw new InvalidDataException("GUI 目标登记无效或重复。");
        var target = targets.SingleOrDefault(t => t.Id == id && t.ControlHost.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase));
        return target ?? throw new InvalidOperationException("GUI 目标未在当前控制主机登记。");
    }

    internal static void SetStorageIdentity(string root, string id, string storeId)
    {
        if (!Guid.TryParseExact(storeId, "N", out _) || storeId.Length != 32) throw new InvalidDataException("GUI 数据标识无效。");
        var path = Path.Combine(root, "targets.json");
        var targets = Read<GuiTarget[]>(path, 1024 * 1024);
        var index = Array.FindIndex(targets, target => target.Id == id);
        if (index < 0) throw new InvalidOperationException("GUI 目标未登记。");
        var existingStore = targets[index].StoreId;
        if (existingStore is not null && !existingStore.Equals(storeId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("GUI 目标已经绑定另一份数据存储。");
        targets[index] = targets[index] with { StoreId = storeId };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(targets, Json);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(bytes); file.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    internal static string CanonicalEndpoint(string endpoint)
    {
        if (endpoint.StartsWith("pipe:", StringComparison.OrdinalIgnoreCase) && Identifier().IsMatch(endpoint[5..]))
            return "pipe:" + endpoint[5..];
        if (endpoint.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase) && IPEndPoint.TryParse(endpoint[6..], out var ip) &&
            ip.Port > 0 && IPAddress.IsLoopback(ip.Address))
            return "tcp://" + (ip.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(ip.Address.MapToIPv4(), ip.Port) : ip);
        throw new InvalidDataException("GUI 端点需要使用本机命名管道或回环 TCP。");
    }

    internal static void VerifyDirectory(string path)
    {
        const FileAttributes mask = FileAttributes.Directory | FileAttributes.ReparsePoint;
        if ((File.GetAttributes(path) & mask) != FileAttributes.Directory)
            throw new InvalidDataException("GUI 目录必须是登记的本机目录。");
    }

    internal static T Read<T>(string path, int limit)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("GUI 配置文件类型无效。");
        using var stream = File.OpenRead(path);
        if (stream.Length < 1 || stream.Length > limit) throw new InvalidDataException("GUI 配置文件大小无效。");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("GUI 配置读取期间发生变化。");
        return Decode<T>(bytes);
    }

    internal static T Decode<T>(ReadOnlySpan<byte> bytes) => JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException();
    internal static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static string TargetDigest(GuiTarget target) => Digest(JsonSerializer.SerializeToUtf8Bytes(
        target with { Endpoint = CanonicalEndpoint(target.Endpoint) }, Json));

    internal static GuiApproval VerifyPackage(string root, ReadOnlyMemory<byte> image, GuiPackage package,
        GuiTarget target, GuiComponentIdentity identity)
    {
        if (package.Format != "ATE.NET/Gui/1" || package.Plan.Length is < 1 or > 1024 * 1024 ||
            package.StepsVersion != 1 || package.TargetAlias != target.Alias || !IsIdentifier(package.ProjectId) ||
            package.RequiredOperations.Length > 32 || package.RequiredOperations.Any(string.IsNullOrWhiteSpace) ||
            package.RequiredOperations.Distinct(StringComparer.Ordinal).Count() != package.RequiredOperations.Length)
            throw new InvalidDataException("GUI 运行包身份或格式无效。");
        string id = Digest(image.Span);
        string approvals = Path.Combine(root, "approvals");
        VerifyDirectory(approvals);
        var approved = Read<GuiApproval>(Path.Combine(approvals, id + ".json"), 64 * 1024);
        if (approved.Targets is not { Length: > 0 and <= 1024 } ||
            approved.Targets.Distinct(StringComparer.Ordinal).Count() != approved.Targets.Length ||
            !approved.Targets.Contains(TargetDigest(target), StringComparer.Ordinal) ||
            approved.PackageId != id || approved.ProjectId != package.ProjectId || approved.PlanId != package.Id ||
            approved.PlanVersion != package.Version || approved.ContentId != package.ContentId || approved.TargetPolicyVersion != target.PolicyVersion ||
            approved.StepsVersion != package.StepsVersion || approved.Implementations.Count != identity.ImplementationDigests.Count ||
            approved.Implementations.Any(pair => identity.ImplementationDigests.GetValueOrDefault(pair.Key) != pair.Value))
            throw new InvalidDataException("GUI 发布审批与当前快照、目标策略或组件版本不一致。");
        return approved;
    }
}
