using MacAllocator.Contracts;
using MacAllocator.Endpoints;
using MacAllocator.Persistence;
using MacAllocator.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MacAllocator.Pages.Admin;

public class AllocateModel(MacAllocatorDbContext database, AllocationService service) : AdminPage
{
    [BindProperty] public Guid PoolId { get; set; }
    [BindProperty] public string? Devices { get; set; }
    [BindProperty] public Guid Batch { get; set; }
    public IReadOnlyList<MacPoolResponse> Pools { get; private set; } = [];
    public List<DeviceInterfaceRequest?> Preview { get; } = [];
    public bool Confirming { get; private set; }

    public async Task OnGetAsync(Guid? pool, CancellationToken token)
    {
        Batch = Guid.NewGuid();
        PoolId = pool ?? Guid.Empty;
        await LoadAsync(token);
    }

    private async Task LoadAsync(CancellationToken token)
    {
        Pools = (await database.MacPools.AsNoTracking().OrderBy(p => p.Name).ThenBy(p => p.StartValue)
            .ToListAsync(token)).Select(MacPoolResponse.FromEntity).ToList();
    }

    public async Task<IActionResult> OnPostAsync(string? action, CancellationToken token)
    {
        await LoadAsync(token);
        if (Batch == Guid.Empty || !ModelState.IsValid)
        {
            return BadRequest();
        }
        if (action == "edit")
        {
            return Page();
        }
        if (!Pools.Any(p => p.Id == PoolId))
        {
            ModelState.AddModelError("", "请选择有效的地址池。");
            return Page();
        }
        var distinct = new HashSet<DeviceInterfaceRequest>();
        var lineNumber = 0;
        foreach (var row in (Devices ?? "").Split('\n'))
        {
            lineNumber++;
            var line = row.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            var separator = line.LastIndexOfAny([',', '，', '\t']);
            var serial = separator < 1 ? "" : line[..separator].Trim();
            if (serial.Length is < 1 or > 200 || serial.Any(char.IsControl) ||
                !ushort.TryParse(line[(separator + 1)..].Trim(), out var port))
            {
                ModelState.AddModelError("", $"第 {lineNumber} 行格式有误。请输入设备序列号和 0 至 65535 的网口编号，以逗号分隔。");
                return Page();
            }
            var item = new DeviceInterfaceRequest(serial, port);
            if (!distinct.Add(item))
            {
                ModelState.AddModelError("", $"第 {lineNumber} 行的设备网口重复。");
                return Page();
            }
            Preview.Add(item);
        }
        if (Preview.Count is < 1 or > 1000)
        {
            ModelState.AddModelError("", "每批申请需要 1 至 1000 个网口。");
            return Page();
        }
        if (action != "confirm")
        {
            Confirming = true;
            return Page();
        }
        var result = await AllocationEndpoints.AllocateAsync(new(PoolId, Preview), $"web-{Batch:N}",
            HttpContext, service, token);
        if (result is IValueHttpResult { Value: AllocationResponse allocation })
        {
            Notice = allocation.ReusedExisting ? "已复用原绑定，未消耗新地址。" : "已确认永久绑定。";
            return RedirectToPage("Records", new { batch = allocation.AllocationId });
        }
        ShowError(result);
        return Page();
    }
}
