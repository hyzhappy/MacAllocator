using Newtonsoft.Json;

namespace MacAllocator.Client;

public sealed class CreateAddressBlockRequest
{
    public string Name { get; set; } = "";
    public string Prefix { get; set; } = "";
    public int PrefixLength { get; set; }
    public string RegistrationNumber { get; set; } = "";
    public string? Notes { get; set; }
}

public sealed class CreateMacPoolRequest
{
    public Guid AddressBlockId { get; set; }
    public string Name { get; set; } = "";
    public string StartAddress { get; set; } = "";
    public string EndAddress { get; set; } = "";
    public string? Notes { get; set; }
    public bool IsEnabled { get; set; } = true;
}

public sealed class UpdateMacPoolRequest
{
    public string? Name { get; set; }
    public bool? IsEnabled { get; set; }

    // Omitted notes leave the database untouched. Assigning null explicitly clears notes.
    private string? notes;
    private bool notesSpecified;
    public string? Notes
    {
        get => notes;
        set
        {
            notes = value;
            notesSpecified = true;
        }
    }

    internal Dictionary<string, object?> ToPatch()
    {
        var fields = new Dictionary<string, object?>();
        if (Name != null)
        {
            fields["name"] = Name;
        }
        if (IsEnabled.HasValue)
        {
            fields["isEnabled"] = IsEnabled.Value;
        }
        if (notesSpecified)
        {
            fields["notes"] = Notes;
        }
        return fields;
    }
}

public sealed class DeviceInterface
{
    public DeviceInterface(string deviceSerial, int interfaceIndex)
    {
        DeviceSerial = deviceSerial;
        InterfaceIndex = interfaceIndex;
    }

    public string DeviceSerial { get; }
    public int InterfaceIndex { get; }
}

[JsonObject(ItemRequired = Required.Always)]
public sealed class AddressBlock
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Prefix { get; set; } = "";
    public int PrefixLength { get; set; }
    public string BlockType { get; set; } = "";
    public string StartAddress { get; set; } = "";
    public string EndAddress { get; set; } = "";
    public long Capacity { get; set; }
    public string RegistrationNumber { get; set; } = "";
    [JsonProperty(Required = Required.Default)]
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

[JsonObject(ItemRequired = Required.Always)]
public sealed class MacPool
{
    public Guid Id { get; set; }
    public Guid AddressBlockId { get; set; }
    public string Name { get; set; } = "";
    [JsonProperty(Required = Required.Default)]
    public string? Notes { get; set; }
    public string StartAddress { get; set; } = "";
    public string EndAddress { get; set; } = "";
    [JsonProperty(Required = Required.Default)]
    public string? NextAddress { get; set; }
    public long Capacity { get; set; }
    public long AllocatedCount { get; set; }
    public long RemainingCount { get; set; }
    public bool IsEnabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

[JsonObject(ItemRequired = Required.Always)]
public sealed class MacAssignment
{
    public string DeviceSerial { get; set; } = "";
    public int InterfaceIndex { get; set; }
    public string Mac { get; set; } = "";
    public Guid PoolId { get; set; }
    public Guid OriginalAllocationId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

[JsonObject(ItemRequired = Required.Always)]
public sealed class Allocation
{
    public Guid AllocationId { get; set; }
    public Guid PoolId { get; set; }
    public bool ReusedExisting { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public IReadOnlyList<MacAssignment> Assignments { get; set; } = Array.Empty<MacAssignment>();
}
