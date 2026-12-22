namespace MacAllocator.Domain;

public sealed class MacPool
{
    public Guid Id { get; set; }
    public Guid AddressBlockId { get; set; }
    // The composite foreign key makes the copied bounds authoritative and prevents
    // a parent range change from invalidating existing pools.
    public long AddressBlockStartValue { get; set; }
    public long AddressBlockEndValue { get; set; }
    public string Name { get; set; } = "";
    public string? Notes { get; set; }
    public long StartValue { get; set; }
    public long EndValue { get; set; }
    public long NextValue { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}
