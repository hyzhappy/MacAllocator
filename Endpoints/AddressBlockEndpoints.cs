using MacAllocator.Contracts;
using MacAllocator.Domain;
using MacAllocator.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MacAllocator.Endpoints;

public static class AddressBlockEndpoints
{
    public static void MapAddressBlockEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/address-blocks")
            .WithTags("IEEE address blocks").RequireAuthorization("Administrator");
        group.MapPost("/", CreateAsync).WithName("CreateAddressBlock");
        group.MapGet("/", ListAsync).WithName("GetAddressBlocks");
        group.MapGet("/{id:guid}", GetAsync).WithName("GetAddressBlock");
    }

    internal static async Task<IResult> CreateAsync(
        CreateAddressBlockRequest request, MacAllocatorDbContext database, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
        {
            errors["name"] = ["Name is required and must not exceed 200 characters."];
        }

        if (string.IsNullOrWhiteSpace(request.RegistrationNumber) || request.RegistrationNumber.Trim().Length > 200)
        {
            errors["registrationNumber"] = ["RegistrationNumber is required and must not exceed 200 characters."];
        }

        if (request.Notes?.Length > 2000)
        {
            errors["notes"] = ["Notes must not exceed 2000 characters."];
        }

        long endValue = 0;
        if (!MacAddress.TryParse(request.Prefix, out var prefix))
        {
            errors["prefix"] = ["Provide a complete 48-bit MAC address, for example 00:11:22:00:00:00."];
        }
        else if (!IeeeAddressBlock.TryGetRange(prefix, request.PrefixLength, out endValue, out var error))
        {
            errors["prefix"] = [error];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var block = new IeeeAddressBlock
        {
            Id = Guid.NewGuid(), Name = request.Name!.Trim(), StartValue = prefix.Value, EndValue = endValue,
            PrefixLength = request.PrefixLength, RegistrationNumber = request.RegistrationNumber!.Trim(),
            Notes = request.Notes?.Trim(), CreatedAt = DateTimeOffset.UtcNow
        };
        database.AddressBlocks.Add(block);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.ExclusionViolation, ConstraintName: "EX_IeeeAddressBlocks_NoOverlap" })
        {
            return Results.Problem(statusCode: 409, title: "Address block overlaps an existing block.",
                extensions: new Dictionary<string, object?> { ["code"] = "address_block_overlap" });
        }

        return Results.Created($"/api/v1/address-blocks/{block.Id}", AddressBlockResponse.FromEntity(block));
    }

    private static async Task<IResult> ListAsync(
        MacAllocatorDbContext database, CancellationToken cancellationToken, int offset = 0, int limit = 50)
    {
        if (offset < 0 || limit is < 1 or > 200)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["pagination"] = ["Offset must be nonnegative; limit must be between 1 and 200."]
            });
        }

        var blocks = await database.AddressBlocks.AsNoTracking()
            .OrderBy(block => block.StartValue).ThenBy(block => block.Id)
            .Skip(offset).Take(limit).ToListAsync(cancellationToken);
        return Results.Ok(blocks.Select(AddressBlockResponse.FromEntity));
    }

    private static async Task<IResult> GetAsync(
        Guid id, MacAllocatorDbContext database, CancellationToken cancellationToken)
    {
        var block = await database.AddressBlocks.AsNoTracking()
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        return block is null
            ? Results.Problem(statusCode: 404, title: "Address block not found.")
            : Results.Ok(AddressBlockResponse.FromEntity(block));
    }
}
