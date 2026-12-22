using System.Text.Json;
using System.Text.Json.Serialization;
using Ate.Devices;
using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate.Extensions;

internal sealed record DriverInstall(DriverPackage Package, DeviceAudience Grant)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DeviceAudience LeaseGrant { get; init; }
    internal DeviceDriver Driver => Package.Driver;
}
internal sealed record DriverSelection(string Id, string Active, string? Previous);

/// <summary>One revision of locally installed versions, exact approvals and selections for both application roles.</summary>
internal sealed record DeviceCatalog(DriverInstall[] Installed, DriverSelection[] Selected, TestExtensionId[] Disabled)
{
    internal static DeviceCatalog Empty => new([], [], []);

    internal DriverInstall Find(string digest) => Installed.SingleOrDefault(i => i.Driver.Digest == digest)
        ?? throw new InvalidDataException("没有安装该摘要的驱动。");

    internal DriverSelection? Selection(string id) => Selected.SingleOrDefault(s => s.Id == id);
    internal bool Active(DeviceDriver driver) => Selection(driver.Id)?.Active == driver.Digest;

    internal void Validate()
    {
        if (Installed is not { Length: <= 128 } || Selected is not { Length: <= 128 } || Disabled == null ||
            Disabled.Distinct().Count() != Disabled.Length || Disabled.Any(id => !DeviceModules.All.Any(m => m.Identity == id && !m.Fixed)))
            throw new InvalidDataException("本机设备扩展目录无效。");
        var versions = new HashSet<(string, string)>();
        foreach (var entry in Installed)
        {
            if (entry?.Package?.Driver == null || !Enum.IsDefined(entry.Grant) || !Enum.IsDefined(entry.LeaseGrant) ||
                !entry.Grant.HasFlag(entry.LeaseGrant) || entry.LeaseGrant != DeviceAudience.None && !entry.Driver.RequestLeases)
                throw new InvalidDataException("本机设备扩展记录无效。");
            entry.Package.Check();
            if (!versions.Add((entry.Driver.Id, entry.Driver.Version)))
                throw new InvalidDataException("设备扩展存在重复版本。");
        }
        DeviceHost.CheckContracts(Installed.Select(i => i.Driver));
        var ids = new HashSet<string>();
        foreach (var item in Selected)
            if (item == null || !ids.Add(item.Id) || Find(item.Active).Driver.Id != item.Id ||
                item.Previous != null && (item.Active == item.Previous || Find(item.Previous).Driver.Id != item.Id))
                throw new InvalidDataException("本机设备扩展选择与已安装版本不符。");
    }

    internal void CheckModules(DeviceDriver driver)
    {
        foreach (var requirement in DeviceModules.Dependencies(driver))
            if (Disabled.Contains(requirement))
                throw new InvalidDataException($"驱动 {driver.Id} 所需扩展 {requirement.Id} v{requirement.Version} 已停用。");
    }

    internal void Authorize(DeviceDriver driver, DeviceAudience audience, bool segmented = false)
    {
        driver.Validate();
        CheckModules(driver);
        if (DeviceModules.BuiltIn(driver)) return;
        if (audience is not (DeviceAudience.Studio or DeviceAudience.Runner) || !Active(driver) ||
            Find(driver.Digest) is not { } installation || installation.Driver != driver || !installation.Grant.HasFlag(audience))
            throw new InvalidDataException($"本机未授权 {audience} 使用 {driver.Id}@{driver.Version} 的确切内容。");
        if (segmented && !installation.LeaseGrant.HasFlag(audience))
            throw new InvalidDataException($"本机未核准 {audience} 分时使用 {driver.Id}@{driver.Version}。");
    }

    internal DeviceDriver[] Available(DeviceAudience audience) => Installed
        .Where(i => Active(i.Driver) && i.Grant.HasFlag(audience) && !i.Package.Requires.Any(Disabled.Contains))
        .Select(i => i.Driver).ToArray();

    internal DeviceCatalog Install(DriverPackage package)
    {
        package.Check();
        var driver = package.Driver;
        var prior = Installed.SingleOrDefault(i => i.Driver.Id == driver.Id && i.Driver.Version == driver.Version);
        if (prior != null)
        {
            if (prior.Driver != driver) throw new InvalidDataException("相同驱动版本的内容不同，请使用新版本号。");
            return this;
        }
        DeviceHost.CheckContracts(Installed.Select(i => i.Driver).Append(driver));
        return this with { Installed = [..Installed, new(package, DeviceAudience.None)] };
    }

    internal DeviceCatalog Enable(string digest, DeviceAudience grant)
    {
        if (grant == DeviceAudience.None || !Enum.IsDefined(grant)) throw new InvalidDataException("请明确选择授权范围。");
        var item = Find(digest);
        CheckModules(item.Driver);
        var current = Selection(item.Driver.Id);
        var selection = current?.Active == digest ? current : new DriverSelection(item.Driver.Id, digest, current?.Active);
        return this with
        {
            Selected = [..Selected.Where(s => s.Id != item.Driver.Id), selection],
            Installed = Installed.Select(entry => entry == item ? entry with
                { Grant = grant, LeaseGrant = entry.LeaseGrant & grant } : entry).ToArray()
        };
    }

    internal DeviceCatalog GrantLeases(string digest, DeviceAudience audience)
    {
        var item = Find(digest);
        if (!Enum.IsDefined(audience) || audience != DeviceAudience.None &&
            (!Active(item.Driver) || !item.Driver.RequestLeases || !item.Grant.HasFlag(audience)))
            throw new InvalidDataException("请先启用申请分时的确切版本，分时权限不能超出运行权限。");
        if (audience != DeviceAudience.None) { item.Package.Check(); CheckModules(item.Driver); }
        return this with { Installed = Installed.Select(e => e == item ? e with { LeaseGrant = audience } : e).ToArray() };
    }

    internal DeviceCatalog Rollback(string active)
    {
        var item = Find(active);
        if (Selection(item.Driver.Id) is not { Previous: { } previous } selection || selection.Active != active)
            throw new InvalidDataException("当前版本已变化或没有可回滚的历史版本。");
        var target = Find(previous);
        if (target.Grant == DeviceAudience.None) throw new InvalidDataException("历史版本已撤销授权，请重新核对后启用。");
        return Enable(previous, target.Grant);
    }

    internal DeviceCatalog Disable(string digest)
    {
        var item = Find(digest);
        return this with { Installed = Installed.Select(e => e == item ? e with
            { Grant = DeviceAudience.None, LeaseGrant = DeviceAudience.None } : e).ToArray() };
    }

    internal DeviceCatalog Remove(string digest)
    {
        var item = Find(digest);
        if (item.Grant != DeviceAudience.None) throw new InvalidDataException("请先撤销该版本的授权。");
        return this with
        {
            Installed = Installed.Where(e => e != item).ToArray(),
            Selected = Selected.Where(s => s.Active != digest)
                .Select(s => s.Previous == digest ? s with { Previous = null } : s).ToArray()
        };
    }

    internal DeviceCatalog Toggle(string id, bool enabled)
    {
        var module = DeviceModules.All.SingleOrDefault(m => m.Identity.Id == id && !m.Fixed)
            ?? throw new InvalidDataException("找不到可切换的内置扩展。");
        if (enabled)
        {
            var requirements = DeviceModules.Resolve(module.Requires, DeviceModules.All);
            if (requirements.FirstOrDefault(Disabled.Contains) is { } missing)
                throw new InvalidDataException($"请先启用依赖 {missing.Id}。");
        }
        var disabled = Disabled.Where(x => x != module.Identity);
        return this with { Disabled = enabled ? [..disabled] : [..disabled, module.Identity] };
    }
}

/// <summary>The catalog is local host policy. A project, a working folder and a station file cannot choose its location.</summary>
internal sealed class DeviceExtensionStore
{
    private const int MaximumBytes = 24 * 1024 * 1024;
    private const string Format = "ATE.NET/DeviceCatalog/1";
    private sealed record FileImage(string Format, DeviceCatalog Catalog, string Digest);
    private readonly string _root;
    internal DeviceExtensionStore(string root)
    {
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("设备扩展目录需要绝对路径。");
        _root = Path.GetFullPath(root);
    }

    internal static DeviceExtensionStore Local => new(AppContext.GetData("Ate.DeviceExtensionRoot") as string ??
        Environment.GetEnvironmentVariable("ATE_DEVICE_EXTENSION_ROOT") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ate.Net", "DeviceExtensions"));

    private string Index => Path.Combine(_root, "catalog.json");

    internal DeviceCatalog Read()
    {
        FileStream stream;
        try { stream = new FileStream(Index, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return DeviceCatalog.Empty; }
        using (stream)
        {
            if (stream.Length is < 1 or > MaximumBytes) throw new InvalidDataException("本机设备扩展目录大小无效。");
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            var image = JsonSerializer.Deserialize<FileImage>(data, RunPackage.Strict);
            if (image?.Format != Format || image.Catalog == null || image.Digest != PluginPackage.Hash(image.Catalog))
                throw new InvalidDataException("本机设备扩展目录内容已变化，无法核对授权。");
            image.Catalog.Validate();
            return image.Catalog;
        }
    }

    internal DeviceCatalog Update(Func<DeviceCatalog, DeviceCatalog> change)
    {
        Directory.CreateDirectory(_root);
        using var gate = new FileStream(Path.Combine(_root, "catalog.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var next = change(Read());
        next.Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new FileImage(Format, next, PluginPackage.Hash(next)));
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("扩展目录过大，请先卸载不再需要的版本。");
        Write(Index, bytes, overwrite:true);
        return next;
    }

    internal static void Write(string file, byte[] data, bool overwrite)
    {
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk:true);
            }
            File.Move(temporary, file, overwrite);
        }
        finally { File.Delete(temporary); }
    }
}
