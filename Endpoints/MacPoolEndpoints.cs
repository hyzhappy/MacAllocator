using System.Text.Json;
using MacAllocator.Contracts;
using MacAllocator.Domain;
using MacAllocator.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MacAllocator.Endpoints;

public static class MacPoolEndpoints
{
    public static void MapMacPoolEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/mac-pools")
            .WithTags("MAC pools").RequireAuthorization("Administrator");
        group.MapPost("/", CreateAsync).WithName("CreateMacPool");
        group.MapGet("/", ListAsync).WithName("GetMacPools");
        group.MapGet("/{id:guid}", GetAsync).WithName("GetMacPool");
        group.MapPatch("/{id:guid}", UpdateAsync).WithName("UpdateMacPool");
    }

    internal static async Task<IResult> CreateAsync(
        CreateMacPoolRequest request, MacAllocatorDbContext database, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        ValidateName(request.Name, errors);
        if (request.AddressBlockId == Guid.Empty)
        {
            errors["addressBlockId"] = ["AddressBlockId is required."];
        }

        if (request.Notes?.Length > 2000)
        {
            errors["notes"] = ["Notes must not exceed 2000 characters."];
        }

        var validStart = MacAddress.TryParse(request.StartAddress, out var start);
        var validEnd = MacAddress.TryParse(request.EndAddress, out var end);
        if (!validStart)
        {
            errors["startAddress"] = ["Provide a complete 48-bit MAC address."];
        }

        if (!validEnd)
        {
            errors["endAddress"] = ["Provide a complete 48-bit MAC address."];
        }

        if (validStart && validEnd && start.Value > end.Value)
        {
            errors["endAddress"] = ["EndAddress must be greater than or equal to StartAddress."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var block = await database.AddressBlocks.AsNoTracking()
            .SingleOrDefaultAsync(value => value.Id == request.AddressBlockId, cancellationToken);
        if (block is null)
        {
            return Results.Problem(statusCode: 404, title: "Address block not found.",
                extensions: new Dictionary<string, object?> { ["code"] = "address_block_not_found" });
        }

        if (start.Value < block.StartValue || end.Value > block.EndValue)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["range"] = ["The entire pool range must be inside the selected IEEE address block."]
            });
        }

        var pool = new MacPool
        {
            Id = Guid.NewGuid(), AddressBlockId = block.Id,
            AddressBlockStartValue = block.StartValue, AddressBlockEndValue = block.EndValue,
            Name = request.Name!.Trim(), Notes = request.Notes?.Trim(),
            StartValue = start.Value, EndValue = end.Value, NextValue = start.Value,
            IsEnabled = request.IsEnabled, CreatedAt = DateTimeOffset.UtcNow
        };
        database.MacPools.Add(pool);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.ExclusionViolation, ConstraintName: "EX_MacPools_NoOverlap" })
        {
            return Results.Problem(statusCode: 409, title: "Pool overlaps an existing pool, including disabled pools.",
                extensions: new Dictionary<string, object?> { ["code"] = "mac_pool_overlap" });
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            // The address block may have been changed/deleted after the validation read.
            return Results.Problem(statusCode: 409, title: "Address block changed; reload and retry.",
                extensions: new Dictionary<string, object?> { ["code"] = "address_block_changed" });
        }

        return Results.Created($"/api/v1/mac-pools/{pool.Id}", MacPoolResponse.FromEntity(pool));
    }

    private static async Task<IResult> ListAsync(
        MacAllocatorDbContext database, CancellationToken cancellationToken,
        Guid? addressBlockId = null, bool? isEnabled = null, int offset = 0, int limit = 50)
    {
        if (offset < 0 || limit is < 1 or > 200)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["pagination"] = ["Offset must be nonnegative; limit must be between 1 and 200."]
            });
        }

        var query = database.MacPools.AsNoTracking();
        if (addressBlockId.HasValue)
        {
            query = query.Where(pool => pool.AddressBlockId == addressBlockId.Value);
        }

        if (isEnabled.HasValue)
        {
            query = query.Where(pool => pool.IsEnabled == isEnabled.Value);
        }

        var pools = await query.OrderBy(pool => pool.StartValue).ThenBy(pool => pool.Id)
            .Skip(offset).Take(limit).ToListAsync(cancellationToken);
        return Results.Ok(pools.Select(MacPoolResponse.FromEntity));
    }

    private static async Task<IResult> GetAsync(
        Guid id, MacAllocatorDbContext database, CancellationToken cancellationToken)
    {
        var pool = await database.MacPools.AsNoTracking()
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        return pool is null ? NotFound() : Results.Ok(MacPoolResponse.FromEntity(pool));
    }

    internal static async Task<IResult> UpdateAsync(
        Guid id, UpdateMacPoolRequest request, MacAllocatorDbContext database, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Name.ValueKind != JsonValueKind.Undefined)
        {
            if (request.Name.ValueKind != JsonValueKind.String)
            {
                errors["name"] = ["Name must be a nonempty string."];
            }
            else
            {
                ValidateName(request.Name.GetString(), errors);
            }
        }

        if (request.Notes.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) &&
            (request.Notes.ValueKind != JsonValueKind.String || request.Notes.GetString()!.Length > 2000))
        {
            errors["notes"] = ["Notes must be a string of at most 2000 characters, or null."];
        }

        if (request.IsEnabled.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False))
        {
            errors["isEnabled"] = ["IsEnabled must be a boolean."];
        }

        if (request.Name.ValueKind == JsonValueKind.Undefined && request.Notes.ValueKind == JsonValueKind.Undefined &&
            request.IsEnabled.ValueKind == JsonValueKind.Undefined)
        {
            errors["request"] = ["Provide at least one of name, notes, or isEnabled."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        // Update only requested metadata, without writing a stale allocation cursor or
        // overwriting other fields changed concurrently. RETURNING gives one atomic snapshot.
        var setName = request.Name.ValueKind != JsonValueKind.Undefined;
        var name = setName ? request.Name.GetString()!.Trim() : null;
        var setNotes = request.Notes.ValueKind != JsonValueKind.Undefined;
        var notes = request.Notes.ValueKind == JsonValueKind.String ? request.Notes.GetString()!.Trim() : null;
        var setEnabled = request.IsEnabled.ValueKind != JsonValueKind.Undefined;
        var enabled = setEnabled && request.IsEnabled.GetBoolean();
        var updated = await database.MacPools.FromSqlInterpolated($"""
            UPDATE "MacPools"
            SET "Name" = CASE WHEN {setName} THEN {name} ELSE "Name" END,
                "Notes" = CASE WHEN {setNotes} THEN {notes} ELSE "Notes" END,
                "IsEnabled" = CASE WHEN {setEnabled} THEN {enabled} ELSE "IsEnabled" END
            WHERE "Id" = {id}
            RETURNING *
            """).AsNoTracking().ToListAsync(cancellationToken);
        return updated.Count == 0 ? NotFound() : Results.Ok(MacPoolResponse.FromEntity(updated[0]));
    }

    private static void ValidateName(string? name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200)
        {
            errors["name"] = ["Name is required and must not exceed 200 characters."];
        }
    }

    private static IResult NotFound() => Results.Problem(statusCode: 404, title: "MAC pool not found.",
        extensions: new Dictionary<string, object?> { ["code"] = "mac_pool_not_found" });
}
