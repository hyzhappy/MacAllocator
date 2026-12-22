using System.Text.Json;
using MacAllocator.Contracts;
using MacAllocator.Endpoints;
using MacAllocator.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MacAllocator.Pages.Admin;

public class PoolsModel(MacAllocatorDbContext database) : AdminPage
{
    [BindProperty] public CreateMacPoolRequest Input { get; set; } = new(Guid.Empty, null, null, null);
    public IReadOnlyList<AddressBlockResponse> Blocks { get; private set; } = [];
    public IReadOnlyList<MacPoolResponse> Pools { get; private set; } = [];
    public bool Adding { get; private set; }
    public Guid? Editing { get; private set; }

    public async Task OnGetAsync(bool add, Guid? blockId, Guid? edit, CancellationToken token)
    {
        await LoadAsync(token);
        Adding = add || blockId.HasValue;
        if (blockId.HasValue)
        {
            Input = Input with { AddressBlockId = blockId.Value };
        }
        if (edit.HasValue && Pools.FirstOrDefault(p => p.Id == edit) is { } pool)
        {
            Editing = edit;
            Input = new(pool.AddressBlockId, pool.Name, pool.StartAddress, pool.EndAddress, pool.Notes, pool.IsEnabled);
        }
    }

    private async Task LoadAsync(CancellationToken token)
    {
        Blocks = (await database.AddressBlocks.AsNoTracking().OrderBy(b => b.StartValue)
            .ToListAsync(token)).Select(AddressBlockResponse.FromEntity).ToList();
        Pools = (await database.MacPools.AsNoTracking().OrderBy(p => p.StartValue)
            .ToListAsync(token)).Select(MacPoolResponse.FromEntity).ToList();
    }

    public async Task<IActionResult> OnPostAsync(Guid? edit, CancellationToken token)
    {
        Editing = edit;
        Adding = !edit.HasValue;
        if (ModelState.IsValid)
        {
            var result = edit.HasValue
                ? await MacPoolEndpoints.UpdateAsync(edit.Value, new UpdateMacPoolRequest(
                    JsonSerializer.SerializeToElement(Input.Name), JsonSerializer.SerializeToElement(Input.Notes),
                    default), database, token)
                : await MacPoolEndpoints.CreateAsync(Input, database, token);
            if (result is IValueHttpResult { Value: MacPoolResponse pool })
            {
                Notice = $"已{(edit.HasValue ? "更新" : "创建")}地址池「{pool.Name}」。";
                return RedirectToPage();
            }
            ShowError(result);
        }
        await LoadAsync(token);
        return Page();
    }

    public async Task<IActionResult> OnPostToggleAsync(Guid id, bool? enable, CancellationToken token)
    {
        if (!ModelState.IsValid || !enable.HasValue)
        {
            return BadRequest();
        }
        var result = await MacPoolEndpoints.UpdateAsync(id,
            new UpdateMacPoolRequest(default, default, JsonSerializer.SerializeToElement(enable.Value)), database, token);
        if (result is IValueHttpResult { Value: MacPoolResponse pool })
        {
            Notice = $"已{(pool.IsEnabled ? "启用" : "停用")}地址池「{pool.Name}」。";
            return RedirectToPage();
        }
        ShowError(result);
        await LoadAsync(token);
        return Page();
    }
}
