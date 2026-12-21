using System.Collections.Immutable;

namespace Ate.DeviceSdk;

[Flags]
public enum DeviceLeaseScope { None = 0, Operation = 1, Item = 2 }

/// <summary>Only passive, stateless reads can be handed over without a reset.
/// The host serializes communication on the parent instrument, waits for a confirmed
/// reply and quarantines the entire parent on an uncertain result. The declaration
/// grants no authority until the host verifies the exact driver and binding.</summary>
public sealed record DeviceLeaseCapabilities(
    DeviceLeaseScope Scopes, ImmutableArray<string> PassiveReads, int IndependentChannels = 0)
{
    public void Validate()
    {
        if (Scopes == DeviceLeaseScope.None || (Scopes & ~(DeviceLeaseScope.Operation | DeviceLeaseScope.Item)) != 0)
            throw new InvalidDataException("设备分时范围无效。");
        if (IndependentChannels is < 0 or 1 or > 4096)
            throw new InvalidDataException("独立通道数应为 0（仅整机）或 2 至 4096。");
        if (PassiveReads.IsDefaultOrEmpty || PassiveReads.Length > 256 ||
            PassiveReads.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 128 ||
                name.Trim() != name || name.Any(char.IsControl)) ||
            PassiveReads.Distinct(StringComparer.Ordinal).Count() != PassiveReads.Length)
            throw new InvalidDataException("无状态读操作清单为空、重复或名称无效。");
    }

    public bool Supports(DeviceLeaseScope scope) =>
        scope is DeviceLeaseScope.Operation or DeviceLeaseScope.Item && (Scopes & scope) == scope;
}
