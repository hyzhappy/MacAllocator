namespace MacAllocator.Domain;

public sealed class AllocationRequest
{
    public Guid Id { get; set; }
    public Guid PoolId { get; set; }
    public string ClientId { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public string TraceId { get; set; } = "";
    public int InterfaceCount { get; set; }
    public bool ReusedExisting { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<AllocationItem> Items { get; set; } = [];
}
