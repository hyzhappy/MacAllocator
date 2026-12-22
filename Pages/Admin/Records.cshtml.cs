using MacAllocator.Contracts;
using MacAllocator.Domain;
using MacAllocator.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MacAllocator.Pages.Admin;

public class RecordsModel(MacAllocatorDbContext database) : AdminPage
{
    public const int PageSize = 20;
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? Pool { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? Batch { get; set; }
    [BindProperty(SupportsGet = true)] public int Number { get; set; } = 1;
    public Dictionary<Guid, string> PoolNames { get; private set; } = [];
    public IReadOnlyList<AssignmentResponse> Rows { get; private set; } = [];
    public AllocationRequest? RequestInfo { get; private set; }
    public bool HasNext { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        if (!ModelState.IsValid || Number is < 1 or > int.MaxValue / PageSize || Query?.Length > 200)
        {
            return BadRequest();
        }
        PoolNames = await database.MacPools.OrderBy(p => p.Name).ToDictionaryAsync(p => p.Id, p => p.Name, token);
        if (Batch.HasValue)
        {
            RequestInfo = await database.AllocationRequests.AsNoTracking()
                .Include(r => r.Items).ThenInclude(i => i.Assignment).SingleOrDefaultAsync(r => r.Id == Batch, token);
            if (RequestInfo == null)
            {
                return NotFound();
            }
            Rows = AllocationResponse.FromEntity(RequestInfo).Assignments;
            return Page();
        }

        var query = database.MacAssignments.AsNoTracking();
        if (Pool.HasValue)
        {
            query = query.Where(a => a.PoolId == Pool);
        }
        if (!string.IsNullOrWhiteSpace(Query))
        {
            var serial = Query.Trim();
            var value = MacAddress.TryParse(serial, out var mac) ? mac.Value : -1;
            query = query.Where(a => a.DeviceSerial == serial || a.MacValue == value);
        }
        var rows = await query.OrderByDescending(a => a.CreatedAt).ThenBy(a => a.MacValue)
            .Skip((Number - 1) * PageSize).Take(PageSize + 1).ToListAsync(token);
        HasNext = rows.Count > PageSize;
        Rows = rows.Take(PageSize).Select(AssignmentResponse.FromEntity).ToList();
        return Page();
    }
}
