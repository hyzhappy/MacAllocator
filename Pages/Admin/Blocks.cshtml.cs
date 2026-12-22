using MacAllocator.Contracts;
using MacAllocator.Endpoints;
using MacAllocator.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MacAllocator.Pages.Admin;

public class BlocksModel(MacAllocatorDbContext database) : AdminPage
{
    [BindProperty] public CreateAddressBlockRequest Input { get; set; } = new(null, null, 24, null, null);
    public IReadOnlyList<AddressBlockResponse> Blocks { get; private set; } = [];
    public bool Adding { get; private set; }

    public async Task OnGetAsync(bool add, CancellationToken token)
    {
        Adding = add;
        Blocks = (await database.AddressBlocks.AsNoTracking().OrderBy(b => b.StartValue)
            .ToListAsync(token)).Select(AddressBlockResponse.FromEntity).ToList();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken token)
    {
        if (ModelState.IsValid)
        {
            var result = await AddressBlockEndpoints.CreateAsync(Input, database, token);
            if (result is IValueHttpResult { Value: AddressBlockResponse block })
            {
                Notice = $"已添加地址块「{block.Name}」。";
                return RedirectToPage();
            }
            ShowError(result);
        }
        await OnGetAsync(true, token);
        return Page();
    }
}
