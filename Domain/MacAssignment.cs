namespace MacAllocator.Domain;

public sealed class MacAssignment
{
    public long MacValue { get; set; }
    public Guid PoolId { get; set; }
    public Guid OriginalAllocationId { get; set; }
    public string DeviceSerial { get; set; } = "";
    public int InterfaceIndex { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AllocationItem
{
    public Guid AllocationId { get; set; }
    public int Position { get; set; }
    public Guid PoolId { get; set; }
    public long MacValue { get; set; }
    public MacAssignment Assignment { get; set; } = null!;
}
