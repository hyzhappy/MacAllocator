using System.Text.Json;
using System.Text.Json.Serialization;
using MacAllocator.Domain;

namespace MacAllocator.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateMacPoolRequest(
    Guid AddressBlockId, string? Name, string? StartAddress, string? EndAddress,
    string? Notes = null, bool IsEnabled = true);

// Undefined means omitted; explicit null clears notes but is invalid for name/isEnabled.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateMacPoolRequest(JsonElement Name, JsonElement Notes, JsonElement IsEnabled);

public sealed record MacPoolResponse(
    Guid Id, Guid AddressBlockId, string Name, string? Notes,
    string StartAddress, string EndAddress, string? NextAddress,
    long Capacity, long AllocatedCount, long RemainingCount,
    bool IsEnabled, DateTimeOffset CreatedAt)
{
    public static MacPoolResponse FromEntity(MacPool pool) => new(
        pool.Id, pool.AddressBlockId, pool.Name, pool.Notes,
        new MacAddress(pool.StartValue).ToString(), new MacAddress(pool.EndValue).ToString(),
        pool.NextValue <= pool.EndValue ? new MacAddress(pool.NextValue).ToString() : null,
        pool.EndValue - pool.StartValue + 1, pool.NextValue - pool.StartValue,
        pool.EndValue - pool.NextValue + 1, pool.IsEnabled, pool.CreatedAt);
}
