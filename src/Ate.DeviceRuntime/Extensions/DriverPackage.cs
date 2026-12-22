using System.Text.Json;
using Ate.Devices;
using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate.Extensions;

/// <summary>A device extension carries a restricted script and exact dependencies, never approval or endpoint data.</summary>
internal sealed record DriverPackage(string Format, DeviceDriver Driver, TestExtensionId[] Requires, string Checksum)
{
    private static string FormatFor(DeviceDriver driver) =>
        driver.RequestLeases ? "ATE.NET/DeviceExtension/4" :
        driver.Definition == null ? "ATE.NET/DeviceExtension/1" :
        driver.Domain.ReaderVersion == 6 ? "ATE.NET/DeviceExtension/3" : "ATE.NET/DeviceExtension/2";
    private const int MaximumBytes = 512 * 1024;
    private string Expected() => PluginPackage.Hash(new { Format, Driver, Requires });

    internal static DriverPackage Create(DeviceDriver driver, bool requestLeases = false)
    {
        if (requestLeases) driver = (driver with { RequestLeases = true }).Seal();
        DeviceModules.CheckScript(driver);
        var original = new DriverPackage(FormatFor(driver), driver, DeviceModules.Dependencies(driver), "");
        return original with { Checksum = original.Expected() };
    }

    internal void Check()
    {
        if (Driver == null || Format != FormatFor(Driver) || Requires is not { Length: >= 1 and <= 32 } || Checksum != Expected())
            throw new InvalidDataException("驱动扩展格式或摘要无效。");
        DeviceModules.CheckScript(Driver);
        if (!Requires.SequenceEqual(DeviceModules.Dependencies(Driver)))
            throw new InvalidDataException("驱动依赖与本机扩展不一致。");
    }

    internal static DriverPackage Read(string path)
    {
        var bytes = RunPackage.ReadSnapshot(path, MaximumBytes, default);
        var result = JsonSerializer.Deserialize<DriverPackage>(bytes, RunPackage.Strict)
            ?? throw new InvalidDataException("驱动扩展为空。");
        result.Check();
        return result;
    }

    internal void Save(string path)
    {
        Check();
        if (!string.Equals(Path.GetExtension(path), ".ateext", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("设备扩展包应使用 .ateext 扩展名。");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("驱动扩展文件过大。");
        DeviceExtensionStore.Write(path, bytes, overwrite:false);
    }
}
