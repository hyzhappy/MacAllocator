using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MacAllocator.Contracts;
using MacAllocator.Domain;
using MacAllocator.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MacAllocator.Services;

public sealed record DeviceInterface(string DeviceSerial, int InterfaceIndex);
public sealed record AllocationCommand(
    Guid PoolId, string ClientId, string IdempotencyKey, IReadOnlyList<DeviceInterface> Interfaces, string TraceId);
public sealed record AllocationResult(AllocationResponse? Response, int StatusCode, string? Code = null, string? Title = null)
{
    public static AllocationResult Conflict(string code, string title) => new(null, 409, code, title);
}

public sealed class AllocationService(MacAllocatorDbContext database)
{
    public async Task<AllocationResult> AllocateAsync(AllocationCommand command, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await AllocateInTransactionAsync(command, cancellationToken);
            }
            catch (Exception exception) when (FindPostgresException(exception) is
                { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure })
            {
                // Cross-pool batches competing for the same devices can deadlock on
                // unique keys. The failed transaction is disposed before retrying.
                database.ChangeTracker.Clear();
                if (attempt >= 2)
                {
                    return AllocationResult.Conflict("allocation_concurrency_conflict", "Concurrent allocation conflict; retry with the same idempotency key.");
                }
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "UX_MacAssignments_DeviceInterface" })
            {
                database.ChangeTracker.Clear();
                return AllocationResult.Conflict("device_interface_pool_conflict", "A device interface was concurrently assigned from another pool.");
            }
        }
    }

    private async Task<AllocationResult> AllocateInTransactionAsync(AllocationCommand command, CancellationToken cancellationToken)
    {
        var interfacesJson = JsonSerializer.Serialize(command.Interfaces, JsonSerializerOptions.Web);
        var canonical = JsonSerializer.SerializeToUtf8Bytes(new { poolId = command.PoolId, interfaces = command.Interfaces }, JsonSerializerOptions.Web);
        var requestHash = Convert.ToHexString(SHA256.HashData(canonical));
        var lockBytes = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { command.ClientId, command.IdempotencyKey })));
        var lockKey = BinaryPrimitives.ReadInt32BigEndian(lockBytes);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // One transaction-scoped lock per caller/key; hash collisions only serialize unrelated requests.
        // All instances use the same lock order: idempotency first, then the single pool row.
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({0x4D4143}, {lockKey})", cancellationToken);

        var replay = await database.AllocationRequests.AsNoTracking()
            .Include(value => value.Items).ThenInclude(value => value.Assignment)
            .SingleOrDefaultAsync(value => value.ClientId == command.ClientId && value.IdempotencyKey == command.IdempotencyKey, cancellationToken);
        if (replay is not null)
        {
            return replay.RequestHash == requestHash
                ? new AllocationResult(AllocationResponse.FromEntity(replay), 200)
                : AllocationResult.Conflict("idempotency_key_conflict", "The idempotency key was already used for a different request.");
        }

        var pools = await database.MacPools.FromSqlInterpolated($"""
            SELECT * FROM "MacPools" WHERE "Id" = {command.PoolId} FOR UPDATE
            """).ToListAsync(cancellationToken);
        if (pools.Count == 0)
        {
            return new AllocationResult(null, 404, "mac_pool_not_found", "MAC pool not found.");
        }

        var pool = pools[0];
        // Match exact serial/index pairs, rather than retrieving every port of every device.
        var existing = await database.MacAssignments.FromSqlInterpolated($"""
            SELECT assignment.* FROM "MacAssignments" AS assignment
            JOIN jsonb_to_recordset({interfacesJson}::jsonb)
                AS wanted("deviceSerial" text, "interfaceIndex" integer)
              ON assignment."DeviceSerial" = wanted."deviceSerial" COLLATE "C"
             AND assignment."InterfaceIndex" = wanted."interfaceIndex"
            """).ToListAsync(cancellationToken);
        if (existing.Any(value => value.PoolId != command.PoolId))
        {
            return AllocationResult.Conflict("device_interface_pool_conflict", "A requested device interface belongs to another pool.");
        }

        if (existing.Count > 0 && existing.Count != command.Interfaces.Count)
        {
            return AllocationResult.Conflict("partial_device_assignment", "Some requested interfaces are already assigned; split existing and new interfaces into separate requests.");
        }

        var reused = existing.Count == command.Interfaces.Count;
        if (!reused && !pool.IsEnabled)
        {
            return AllocationResult.Conflict("mac_pool_disabled", "MAC pool is disabled.");
        }

        if (!reused && pool.EndValue - pool.NextValue + 1 < command.Interfaces.Count)
        {
            return AllocationResult.Conflict("mac_pool_exhausted", "The pool has insufficient addresses for the entire batch.");
        }

        // PostgreSQL timestamps have microsecond precision. Normalize before the
        // initial response so a persisted replay is byte-for-byte identical.
        var now = DateTimeOffset.UtcNow;
        var createdAt = new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
        var request = new AllocationRequest
        {
            Id = Guid.NewGuid(), PoolId = command.PoolId, ClientId = command.ClientId,
            IdempotencyKey = command.IdempotencyKey, RequestHash = requestHash,
            TraceId = command.TraceId, InterfaceCount = command.Interfaces.Count,
            ReusedExisting = reused, CreatedAt = createdAt
        };
        database.AllocationRequests.Add(request);
        var existingByInterface = existing.ToDictionary(value => new DeviceInterface(value.DeviceSerial, value.InterfaceIndex));
        for (var position = 0; position < command.Interfaces.Count; position++)
        {
            var device = command.Interfaces[position];
            MacAssignment assignment;
            if (reused)
            {
                assignment = existingByInterface[device];
            }
            else
            {
                assignment = new MacAssignment
                {
                    MacValue = pool.NextValue + position, PoolId = pool.Id,
                    OriginalAllocationId = request.Id, DeviceSerial = device.DeviceSerial,
                    InterfaceIndex = device.InterfaceIndex, CreatedAt = request.CreatedAt
                };
                database.MacAssignments.Add(assignment);
            }

            request.Items.Add(new AllocationItem
            {
                AllocationId = request.Id, Position = position, PoolId = pool.Id,
                MacValue = assignment.MacValue, Assignment = assignment
            });
        }

        if (!reused)
        {
            pool.NextValue += command.Interfaces.Count;
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AllocationResult(AllocationResponse.FromEntity(request), reused ? 200 : 201);
    }

    private static PostgresException? FindPostgresException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres)
            {
                return postgres;
            }
        }

        return null;
    }
}
