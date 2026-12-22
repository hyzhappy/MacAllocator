using MacAllocator.Domain;
using MacAllocator.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MacAllocator.Pages.Admin;

public class ActivityModel(MacAllocatorDbContext database) : AdminPage
{
    public List<AllocationRequest> Requests { get; private set; } = [];
    public Dictionary<Guid, string> PoolNames { get; private set; } = [];
    public int Number { get; private set; }
    public bool HasNext { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token, int number = 1)
    {
        if (number is < 1 or > int.MaxValue / 20)
        {
            return BadRequest();
        }
        Number = number;
        PoolNames = await database.MacPools.ToDictionaryAsync(p => p.Id, p => p.Name, token);
        Requests = await database.AllocationRequests.AsNoTracking().OrderByDescending(r => r.CreatedAt)
            .ThenBy(r => r.Id).Skip((number - 1) * 20).Take(21).ToListAsync(token);
        HasNext = Requests.Count > 20;
        return Page();
    }
}
