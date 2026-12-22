using System.Security.Claims;
using MacAllocator.Contracts;
using MacAllocator.Domain;
using MacAllocator.Persistence;
using MacAllocator.Services;
using Microsoft.EntityFrameworkCore;

namespace MacAllocator.Endpoints;

public static class AllocationEndpoints
{
    public static void MapAllocationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var allocations = endpoints.MapGroup("/api/v1/allocations")
            .WithTags("Permanent MAC allocation").RequireAuthorization("Administrator");
        allocations.MapPost("/", CreateAsync).WithName("AllocateMacAddresses");
        allocations.MapGet("/{id:guid}", GetAsync).WithName("GetAllocation");
        var assignments = endpoints.MapGroup("/api/v1/assignments")
            .WithTags("MAC assignments").RequireAuthorization("Administrator");
        assignments.MapGet("/", ListAssignmentsAsync).WithName("GetAssignments");
        assignments.MapGet("/{mac}", GetAssignmentAsync).WithName("GetAssignmentByMac");
    }

    private static Task<IResult> CreateAsync(
        CreateAllocationRequest request, HttpContext httpContext, AllocationService service, CancellationToken cancellationToken)
    {
        var keyValues = httpContext.Request.Headers["Idempotency-Key"];
        var key = keyValues.Count == 1 ? keyValues[0] : null;
        return AllocateAsync(request, key, httpContext, service, cancellationToken);
    }

    internal static async Task<IResult> AllocateAsync(
        CreateAllocationRequest request, string? key, HttpContext httpContext, AllocationService service,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrEmpty(key) || key.Length > 128 || key.Any(character => character is < '!' or > '~'))
        {
            errors["idempotencyKey"] = ["Supply one Idempotency-Key header containing 1-128 printable ASCII characters without spaces."];
        }

        if (request.PoolId == Guid.Empty)
        {
            errors["poolId"] = ["PoolId is required."];
        }

        var devices = new List<DeviceInterface>();
        if (request.Interfaces is null || request.Interfaces.Count is < 1 or > 1000)
        {
            errors["interfaces"] = ["Provide between 1 and 1000 device interfaces."];
        }
        else
        {
            var distinct = new HashSet<DeviceInterface>();
            for (var position = 0; position < request.Interfaces.Count; position++)
            {
                var item = request.Interfaces[position];
                if (item is null || string.IsNullOrWhiteSpace(item.DeviceSerial) || item.DeviceSerial.Trim().Length > 200 ||
                    item.DeviceSerial.Any(char.IsControl) || item.InterfaceIndex is null or < 0 or > 65535)
                {
                    errors[$"interfaces[{position}]"] = ["Specify a nonempty deviceSerial of at most 200 characters without control characters and an interfaceIndex between 0 and 65535."];
                    continue;
                }

                var device = new DeviceInterface(item.DeviceSerial.Trim(), item.InterfaceIndex.Value);
                if (!distinct.Add(device))
                {
                    errors[$"interfaces[{position}]"] = ["A device interface must appear only once per request."];
                }

                devices.Add(device);
            }
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        // The caller is derived from authenticated claims, never from a request header/body.
        var clientId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? httpContext.User.Identity!.Name!;
        var result = await service.AllocateAsync(new AllocationCommand(
            request.PoolId, clientId, key!, devices, httpContext.TraceIdentifier), cancellationToken);
        if (result.Response is null)
        {
            return Results.Problem(statusCode: result.StatusCode, title: result.Title,
                extensions: new Dictionary<string, object?> { ["code"] = result.Code });
        }

        return result.StatusCode == 201
            ? Results.Created($"/api/v1/allocations/{result.Response.AllocationId}", result.Response)
            : Results.Ok(result.Response);
    }

    private static async Task<IResult> GetAsync(
        Guid id, MacAllocatorDbContext database, CancellationToken cancellationToken)
    {
        var request = await database.AllocationRequests.AsNoTracking()
            .Include(value => value.Items).ThenInclude(value => value.Assignment)
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        return request is null
            ? Results.Problem(statusCode: 404, title: "Allocation not found.")
            : Results.Ok(AllocationResponse.FromEntity(request));
    }

    private static async Task<IResult> ListAssignmentsAsync(
        MacAllocatorDbContext database, CancellationToken cancellationToken,
        string? deviceSerial = null, Guid? poolId = null, int offset = 0, int limit = 50)
    {
        if (offset < 0 || limit is < 1 or > 200 ||
            (deviceSerial is not null && (string.IsNullOrWhiteSpace(deviceSerial) || deviceSerial.Trim().Length > 200 || deviceSerial.Any(char.IsControl))))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["query"] = ["Provide a valid deviceSerial when filtering; offset must be nonnegative and limit must be 1-200."]
            });
        }

        var query = database.MacAssignments.AsNoTracking();
        if (deviceSerial is not null)
        {
            var serial = deviceSerial.Trim();
            query = query.Where(value => value.DeviceSerial == serial);
        }

        if (poolId.HasValue)
        {
            query = query.Where(value => value.PoolId == poolId.Value);
        }

        var assignments = await query.OrderBy(value => value.MacValue).Skip(offset).Take(limit).ToListAsync(cancellationToken);
        return Results.Ok(assignments.Select(AssignmentResponse.FromEntity));
    }

    private static async Task<IResult> GetAssignmentAsync(
        string mac, MacAllocatorDbContext database, CancellationToken cancellationToken)
    {
        if (!MacAddress.TryParse(mac, out var address))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["mac"] = ["Provide a complete 48-bit MAC address."] });
        }

        var assignment = await database.MacAssignments.AsNoTracking()
            .SingleOrDefaultAsync(value => value.MacValue == address.Value, cancellationToken);
        return assignment is null
            ? Results.Problem(statusCode: 404, title: "MAC assignment not found.")
            : Results.Ok(AssignmentResponse.FromEntity(assignment));
    }
}
