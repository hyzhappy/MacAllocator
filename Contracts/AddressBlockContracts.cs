using MacAllocator.Domain;

namespace MacAllocator.Contracts;

public sealed record CreateAddressBlockRequest(
    string? Name, string? Prefix, int PrefixLength, string? RegistrationNumber, string? Notes);

public sealed record AddressBlockResponse(
    Guid Id, string Name, string Prefix, int PrefixLength, string BlockType,
    string StartAddress, string EndAddress, long Capacity,
    string RegistrationNumber, string? Notes, DateTimeOffset CreatedAt)
{
    public static AddressBlockResponse FromEntity(IeeeAddressBlock block) => new(
        block.Id, block.Name, new MacAddress(block.StartValue).ToString(), block.PrefixLength,
        block.PrefixLength switch { 24 => "MA-L", 28 => "MA-M", 36 => "MA-S", _ => "Unknown" },
        new MacAddress(block.StartValue).ToString(), new MacAddress(block.EndValue).ToString(),
        block.EndValue - block.StartValue + 1, block.RegistrationNumber, block.Notes, block.CreatedAt);
}
