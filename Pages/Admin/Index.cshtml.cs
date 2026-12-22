using MacAllocator.Contracts;
using MacAllocator.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MacAllocator.Pages.Admin;

public class IndexModel(MacAllocatorDbContext database) : AdminPage
{
    public int BlockCount { get; private set; }
    public int PoolCount { get; private set; }
    public int EnabledCount { get; private set; }
    public long Capacity { get; private set; }
    public long Allocated { get; private set; }
    public long Available { get; private set; }
    public long Held => Capacity - Allocated - Available;
    public IReadOnlyList<MacPoolResponse> Pools { get; private set; } = [];
    public DateTimeOffset Today { get; } = new(DateTime.UtcNow.Date, TimeSpan.Zero);
    public long[] Trend { get; } = new long[7];

    public async Task OnGetAsync(CancellationToken token)
    {
        BlockCount = await database.AddressBlocks.CountAsync(token);
        var summary = await database.MacPools.GroupBy(p => 1).Select(g => new
        {
            Count = g.Count(),
            Enabled = g.Count(p => p.IsEnabled),
            Total = g.Sum(p => p.EndValue - p.StartValue + 1),
            Used = g.Sum(p => p.NextValue - p.StartValue),
            Free = g.Sum(p => p.IsEnabled ? p.EndValue - p.NextValue + 1 : 0)
        }).SingleOrDefaultAsync(token);
        if (summary != null)
        {
            PoolCount = summary.Count;
            EnabledCount = summary.Enabled;
            Capacity = summary.Total;
            Allocated = summary.Used;
            Available = summary.Free;
        }
        Pools = (await database.MacPools.AsNoTracking().OrderByDescending(p => p.CreatedAt)
            .Take(5).ToListAsync(token)).Select(MacPoolResponse.FromEntity).ToList();
        var start = Today.AddDays(-6);
        var counts = await database.AllocationRequests
            .Where(r => !r.ReusedExisting && r.CreatedAt >= start && r.CreatedAt < Today.AddDays(1))
            .GroupBy(r => r.CreatedAt.UtcDateTime.Day)
            .Select(g => new { Day = g.Key, Count = g.Sum(r => (long)r.InterfaceCount) }).ToListAsync(token);
        foreach (var item in counts)
        {
            // A seven-day UTC window never repeats a day of the month, even across month boundaries.
            Trend[Enumerable.Range(0, Trend.Length).Single(i => start.AddDays(i).Day == item.Day)] = item.Count;
        }
    }
}
