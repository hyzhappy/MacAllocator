using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MacAllocator.Pages.Admin;

public abstract class AdminPage : PageModel
{
    [TempData] public string? Notice { get; set; }

    protected void ShowError(IResult result)
    {
        var problem = (result as IValueHttpResult)?.Value as ProblemDetails;
        var code = problem?.Extensions.TryGetValue("code", out var value) == true ? value as string : null;
        var message = code switch
        {
            "address_block_overlap" => "地址范围与已有 IEEE 地址块重叠。",
            "address_block_not_found" or "address_block_changed" => "所属地址块已变化，请刷新后重试。",
            "mac_pool_overlap" => "地址范围与已有地址池重叠，已停用的池仍保留原范围。",
            "mac_pool_not_found" => "找不到地址池，请刷新后重试。",
            "mac_pool_disabled" => "地址池已停用，不能分配新地址。",
            "mac_pool_exhausted" => "剩余地址不足，整批均未分配。",
            "partial_device_assignment" => "部分网口已有绑定，请将新网口和已有网口分开申请。",
            "device_interface_pool_conflict" => "存在已绑定到其他地址池的网口。",
            "idempotency_key_conflict" => "此申请已提交过其他内容，请先查询分配记录。",
            "allocation_concurrency_conflict" => "分配发生并发冲突，请保留原内容重新提交。",
            _ => ValidationMessage(problem as HttpValidationProblemDetails)
        };
        ModelState.AddModelError("", message);
    }

    private static string ValidationMessage(HttpValidationProblemDetails? problem)
    {
        return problem?.Errors.Keys.FirstOrDefault() switch
        {
            "prefix" => "请输入完整的全球单播 MAC 地址，前缀之后的位必须全为零。",
            "range" => "起止地址都必须在所选 IEEE 地址块的范围内。",
            "startAddress" or "endAddress" => "请输入完整的 MAC 地址，结束地址不能小于起始地址。",
            "name" => "名称不能为空，最多 200 个字符。",
            "registrationNumber" => "请填写不超过 200 个字符的登记编号。",
            "notes" => "备注最多 2000 个字符。",
            "poolId" => "请选择地址池。",
            "interfaces" => "每次需要提交 1 至 1000 个网口。",
            _ => "请检查表单内容后重新提交。"
        };
    }
}
