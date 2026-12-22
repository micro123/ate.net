using System.Collections.Immutable;

namespace Ate.DeviceSdk;

[Flags]
public enum DeviceLeaseScope { None = 0, Operation = 1, Item = 2 }

/// <summary>Host-executed restoration of one configuration register before item handover.</summary>
public sealed record DeviceRegisterRestore(string Write, string Read, double Initial);

/// <summary>Host-controlled output. Delivery requires independent disable and status operations.</summary>
public sealed record DeviceOutputControl(string Enable, string Disable, string Status, string? Setpoint = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SecondarySetpoint { get; init; }
}

/// <summary>Passive reads need no reset. Writable registers require exclusive item ownership and verified restoration.
/// The host serializes communication on the parent instrument, waits for a confirmed
/// reply and quarantines the entire parent on an uncertain result. The declaration
/// grants no authority until the host verifies the exact driver and binding.</summary>
public sealed record DeviceLeaseCapabilities(
    DeviceLeaseScope Scopes, ImmutableArray<string> PassiveReads, int IndependentChannels = 0)
{
    public ImmutableArray<DeviceRegisterRestore> Restore { get; init; } = [];
    public DeviceOutputControl? Output { get; init; }

    public void Validate()
    {
        if (Scopes == DeviceLeaseScope.None || (Scopes & ~(DeviceLeaseScope.Operation | DeviceLeaseScope.Item)) != 0)
            throw new InvalidDataException("设备分时范围无效。");
        if (IndependentChannels is < 0 or 1 or > 4096)
            throw new InvalidDataException("独立通道数应为 0（仅整机）或 2 至 4096。");
        if (PassiveReads.IsDefault || PassiveReads.IsEmpty && Output == null || PassiveReads.Length > 256 ||
            PassiveReads.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 128 ||
                name.Trim() != name || name.Any(char.IsControl)) ||
            PassiveReads.Distinct(StringComparer.Ordinal).Count() != PassiveReads.Length)
            throw new InvalidDataException("无状态读操作清单为空、重复或名称无效。");
        if (Output is {} output)
        {
            string[] commands = output.Setpoint == null ? [output.Enable,output.Disable,output.Status] :
                [output.Enable,output.Disable,output.Status,output.Setpoint];
            if (output.SecondarySetpoint != null) commands = [..commands,output.SecondarySetpoint];
            if (Scopes != DeviceLeaseScope.Item || IndependentChannels != 0 ||
                commands.Any(s=>string.IsNullOrWhiteSpace(s) || s.Length>128 || s.Any(char.IsControl)) ||
                commands.Distinct().Count()!=commands.Length)
                throw new InvalidDataException("持续输出必须按项整机占用，并有独立的开、关、状态回读动作。");
        }
        if (Restore.IsDefault || Restore.Length > 32 || Restore.Length > 0 &&
            (Scopes != DeviceLeaseScope.Item || IndependentChannels != 0 ||
             Restore.Any(r => r == null || string.IsNullOrWhiteSpace(r.Write) || r.Write.Length > 128 ||
                 r.Write.Any(char.IsControl) || r.Write.Trim() != r.Write || PassiveReads.Contains(r.Write) ||
                 !PassiveReads.Contains(r.Read) || !double.IsFinite(r.Initial)) ||
             Restore.DistinctBy(r => r.Write).Count() != Restore.Length ||
             Restore.DistinctBy(r => r.Read).Count() != Restore.Length))
            throw new InvalidDataException("有状态设备必须按项整机占用，并为每个写动作指定唯一的回读方法和恢复值。");
    }

    public bool Supports(DeviceLeaseScope scope) =>
        scope is DeviceLeaseScope.Operation or DeviceLeaseScope.Item && (Scopes & scope) == scope;
}
