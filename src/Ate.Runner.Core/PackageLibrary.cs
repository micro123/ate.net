using Ate.Remote;
using Ate.Scripts;
using Ate.Visual;
using System.Security.Cryptography;
using static Ate.Remote.Protocol;

namespace Ate.Runner;

internal sealed record PackageImage(RunPackage Package, byte[] Bytes)
{
    internal ReleaseInfo Info => PackageLibrary.Info(Package);
    internal PackageImage Bind(StationProfile? profile)
    {
        try { return new(Package.WithStations(profile), Bytes); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException)
        { throw new RemoteError("StationPlanIncompatible"); }
    }
}

internal sealed record VersionIndex(string? Current, string? Previous, string? StationProfileHash, Guid RequestId);
internal sealed record ActivationWork(PackageImage Target, PackageImage? Retained, string? Previous);

internal sealed class PackageLibrary
{
    internal const int CandidateLimit = 128;
    internal const long Quota = 512_000_000;
    private readonly string _index;
    private readonly string _directory;
    private readonly Dictionary<string, ReleaseInfo> _items = [];
    internal VersionIndex Versions { get; private set; } = new(null, null, null, Guid.Empty);
    internal bool NeedsConfirmation { get; private set; }
    internal bool Damaged { get; private set; }
    internal long Bytes { get; private set; }
    internal int Count => _items.Count;
    internal string Staging { get; }

    internal PackageLibrary(string state)
    {
        _index = Path.Combine(state, "versions.json");
        _directory = Path.Combine(state, "packages");
        Staging = Path.Combine(state, "incoming");
        if (Directory.Exists(Staging))
            foreach (var file in Directory.GetFiles(Staging, "*.part"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out _)) File.Delete(file);
        try
        {
            if (File.Exists(_index)) Versions = Durable.Read<VersionIndex>(_index);
            if (Directory.Exists(_directory))
                foreach (string path in Directory.GetFiles(_directory, "*.atepkg"))
                {
                    var id = Path.GetFileNameWithoutExtension(path);
                    Bytes += new FileInfo(path).Length;
                    try { _items.Add(id, Read(id).Info); }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        if (id == Versions.Current || id == Versions.Previous) Damaged = true;
                    }
                }
            if (Versions.Current is { } active && !_items.ContainsKey(active) ||
                Versions.Previous is { } prior && !_items.ContainsKey(prior)) Damaged = true;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Damaged = true; }
    }

    internal static ReleaseInfo Info(RunPackage package) =>
        new(package.PackageId, package.Name, package.Version, package.Digest, package.FormatName);
    internal ReleaseInfo? Find(string? id) => id == null ? null : _items.GetValueOrDefault(id);

    internal Library Describe(RunnerBench bench, Page page)
    {
        Require(page.Offset >= 0 && page.Count is >= 1 and <= 64, "InvalidPage");
        var items = _items.Values.OrderBy(r => r.Name, StringComparer.Ordinal).ThenByDescending(r => r.Version)
            .ThenBy(r => r.PackageId, StringComparer.Ordinal).Skip(page.Offset).Take(page.Count).ToArray();
        int next = page.Offset + items.Length;
        string source = bench.Recovering ? "review" : bench.LoadFailed ? "failed" : NeedsConfirmation ? "unconfirmed" :
            bench.Package == null ? "empty" : bench.LocalFile == null ? "current" : "local";
        return new(bench.Revision, bench.ProfileHash, bench.Package == null ? null : Info(bench.Package), source,
            Find(Versions.Current), Find(Versions.Previous), items, next < Count ? next : null);
    }

    private string PathFor(string id)
    {
        Require(IsDigest(id), "InvalidPackageId");
        return Path.Combine(_directory, id + ".atepkg");
    }

    internal PackageImage Read(string id, CancellationToken token = default)
    {
        string path = PathFor(id);
        Require(File.Exists(path), "PackageNotFound");
        return Verify(path, id, token);
    }

    internal static PackageImage Verify(string file, string id, CancellationToken token)
    {
        var package = RunPackage.Open(file, out var bytes, token);
        Require(package.PackageId == id, "PackageMismatch");
        if (package.Visual != null) _ = Components.ExtensionStore.Verify(package.Visual);
        return new(package, bytes);
    }

    internal static void CheckRuntime(RunPackage package)
    {
        if (!package.UsesWorker) return;
        try { _ = ScriptWorker.Executable(); }
        catch (InvalidOperationException) { throw new RemoteError("WorkerMissing"); }
    }

    internal static string? Restriction(RunPackage package)
    {
        if (package.Visual?.HasPanel == true || package.Visual?.DeviceRoles != null) return "FormatUnsupported";
        if (package.Visual is not { } project || package.UsesWorker) return "ScriptUnsupported";
        if (project.HasInspectionPlan) return "InspectionUnsupported";
        if (package.Operation is { Unique:true } or { Review:true } or { Checks.Length: > 0 }) return "OperatorRequired";
        if (project.Blocks.Any(b => b.Kind == BlockKind.Parallel)) return "ParallelUnsupported";
        if (project.Blocks.Any(b => b.Kind is BlockKind.Component or BlockKind.Call or BlockKind.Cleanup)) return "CompoundUnsupported";
        return null;
    }

    internal static StationPlanInfo DescribePlan(PackageImage image, StationProfile? profile, string? hash, long revision)
    {
        try
        {
            var package = image.Bind(profile).Package;
            var plan = package.Stations;
            var reason = Restriction(package);
            string? runtime = null;
            try { CheckRuntime(package); }
            catch (RemoteError e) { runtime = reason = e.Code; }
            return new(package.PackageId, revision, hash, plan.Independent ? "Independent" : "Batch", plan.MaxParallel,
                [..plan.Ids], [..plan.ScanOrder], reason == null ? [..plan.Ids] : [], runtime, reason);
        }
        catch (RemoteError e)
        {
            return new(image.Package.PackageId, revision, hash, null, 0, [], [], [], e.Code, e.Code);
        }
    }

    internal void Store(PackageImage image, string? part = null)
    {
        var id = image.Package.PackageId;
        var path = PathFor(id);
        if (_items.ContainsKey(id)) return;
        Require(Count < CandidateLimit && Bytes + image.Bytes.Length <= Quota, "Quota");
        Directory.CreateDirectory(_directory);
        if (part == null) Durable.Bytes(path, image.Bytes); else File.Move(part, path);
        _items.Add(id, image.Info);
        Bytes += image.Bytes.Length;
    }

    internal void Restore(RunnerBench bench, bool confirm = false)
    {
        if (Damaged) { bench.SetBlocked("当前版本或保留版本损坏，请本机核对。"); return; }
        if (Versions.Current is not { } id)
        {
            if (confirm) bench.Install(null, bench.Profile, null);
            return;
        }
        if (!confirm && Versions.StationProfileHash != bench.ProfileHash)
        {
            NeedsConfirmation = true;
            bench.SetBlocked("待本机核对台架，请确认原配置或明确选择新的配置。");
            return;
        }
        try
        {
            var image = Read(id).Bind(bench.Profile);
            CheckRuntime(image.Package);
            if (confirm && Versions.StationProfileHash != bench.ProfileHash)
                Persist(Versions with { StationProfileHash = bench.ProfileHash, RequestId = Guid.NewGuid() });
            NeedsConfirmation = false;
            bench.Install(image.Package, bench.Profile, null, bytes:image.Bytes);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            NeedsConfirmation = true;
            bench.SetBlocked("持久版本与本机配置或依赖不匹配。");
        }
    }

    // Capture the whole precondition on the command dispatcher. Prepare outside
    // the dispatcher, then recheck the lease and revision before Persist.
    internal Func<ActivationWork> Prepare(RunnerBench bench, Activation command, CancellationToken token)
    {
        var profile = bench.Profile;
        var live = bench.Package?.PackageId;
        string? source = bench.LocalFile;
        var current = Versions.Current;
        var previous = live != null && live != command.PackageId ? live :
            current != null && current != command.PackageId ? current : Versions.Previous;
        return () =>
        {
            var image = Read(command.PackageId, token).Bind(profile);
            CheckRuntime(image.Package);
            PackageImage? retained = null;
            if (previous != null)
            {
                if (File.Exists(PathFor(previous))) _ = Read(previous, token);
                else
                {
                    Require(previous == live && source != null && File.Exists(source), "PreviousMissing");
                    retained = Verify(source!, previous, token);
                }
            }
            return new(image, retained, previous);
        };
    }

    private void Persist(VersionIndex index)
    {
        Durable.Write(_index, index, replace:true);
        Versions = index;
    }

    internal ActivationResult Commit(RunnerBench bench, Guid requestId, ActivationWork prepared)
    {
        if (prepared.Retained != null) Store(prepared.Retained);
        var target = prepared.Target.Package;
        Persist(new(target.PackageId, prepared.Previous, bench.ProfileHash, requestId));
        NeedsConfirmation = false;
        bench.Install(target, bench.Profile, null, bytes:prepared.Target.Bytes);
        return new(bench.Revision, prepared.Target.Info, Find(prepared.Previous));
    }
}
