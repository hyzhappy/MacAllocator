using System.Net;
using System.Net.Http.Json;
using MacAllocator.Contracts;
using MacAllocator.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace MacAllocator.Tests;

public sealed class MacPoolIntegrationTests
{
    [PostgresFact]
    public async Task CreatePool_PersistsAndReportsCapacityAfterRestart()
    {
        await using var database = await TestDatabase.CreateAsync();
        Guid poolId;
        Guid blockId;
        await using (var factory = new ApiFactory { ConnectionString = database.ConnectionString })
        {
            using var client = factory.CreateAdminClient();
            blockId = await CreateBlockAsync(client);
            var response = await client.PostAsJsonAsync("/api/v1/mac-pools", Request(blockId));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var pool = (await response.Content.ReadFromJsonAsync<MacPoolResponse>())!;
            poolId = pool.Id;
            Assert.Equal(256, pool.Capacity);
            Assert.Equal(256, pool.RemainingCount);
            Assert.Equal(0, pool.AllocatedCount);
            Assert.Equal("00:11:22:00:00:00", pool.NextAddress);
            Assert.True(pool.IsEnabled);
            Assert.Equal($"/api/v1/mac-pools/{poolId}", response.Headers.Location!.OriginalString);
        }

        await using var restartedFactory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var restarted = restartedFactory.CreateAdminClient();
        var persisted = await restarted.GetFromJsonAsync<MacPoolResponse>($"/api/v1/mac-pools/{poolId}");
        Assert.Equal(blockId, persisted!.AddressBlockId);
        Assert.Equal(256, persisted.RemainingCount);
    }

    [PostgresFact]
    public async Task CreatePool_RejectsMissingParentAndOutOfBlockRanges()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = factory.CreateAdminClient();
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync("/api/v1/mac-pools", Request(Guid.NewGuid()))).StatusCode);
        var blockId = await CreateBlockAsync(client);
        foreach (var (start, end) in new[]
        {
            ("00:11:21:FF:FF:FF", "00:11:22:00:00:FF"),
            ("00:11:22:FF:FF:FF", "00:11:23:00:00:00")
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/mac-pools",
                Request(blockId) with { StartAddress = start, EndAddress = end })).StatusCode);
        }

        Assert.Empty((await client.GetFromJsonAsync<MacPoolResponse[]>("/api/v1/mac-pools"))!);
    }

    [PostgresFact]
    public async Task ConcurrentOverlappingPools_OnlyOneSucceeds()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = factory.CreateAdminClient();
        var blockId = await CreateBlockAsync(client);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            client.PostAsJsonAsync("/api/v1/mac-pools", Request(blockId) with
            {
                StartAddress = index % 2 == 0 ? "00:11:22:00:00:00" : "00:11:22:00:00:80"
            })));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Equal(7, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        foreach (var response in responses.Where(response => response.StatusCode == HttpStatusCode.Conflict))
        {
            Assert.Contains("mac_pool_overlap", await response.Content.ReadAsStringAsync());
        }
    }

    [PostgresFact]
    public async Task SingleAddressAndAdjacentPools_AreValidAndFiltersWork()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = factory.CreateAdminClient();
        var blockId = await CreateBlockAsync(client);
        var otherBlockId = await CreateBlockAsync(client, "00:11:23:00:00:00");
        var single = await CreatePoolAsync(client, Request(blockId) with { EndAddress = "00:11:22:00:00:00" });
        Assert.Equal(1, single.Capacity);
        await CreatePoolAsync(client, Request(blockId) with { StartAddress = "00:11:22:00:00:01", IsEnabled = false });
        await CreatePoolAsync(client, Request(otherBlockId) with
        {
            StartAddress = "00:11:23:00:00:00", EndAddress = "00:11:23:00:00:FF"
        });
        var filtered = await client.GetFromJsonAsync<MacPoolResponse[]>(
            $"/api/v1/mac-pools?addressBlockId={blockId}&isEnabled=true");
        Assert.Equal(single.Id, Assert.Single(filtered!).Id);
        var page = await client.GetFromJsonAsync<MacPoolResponse[]>("/api/v1/mac-pools?offset=1&limit=1");
        Assert.Equal("00:11:22:00:00:01", Assert.Single(page!).StartAddress);
    }

    [PostgresFact]
    public async Task PatchPool_ChangesOnlyMetadataAndDisabledPoolStillOccupiesRange()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = factory.CreateAdminClient();
        var blockId = await CreateBlockAsync(client);
        var pool = await CreatePoolAsync(client, Request(blockId) with { Notes = "Keep me" });
        var disabledResponse = await client.PatchAsJsonAsync($"/api/v1/mac-pools/{pool.Id}", new { isEnabled = false });
        Assert.Equal(HttpStatusCode.OK, disabledResponse.StatusCode);
        var disabled = (await disabledResponse.Content.ReadFromJsonAsync<MacPoolResponse>())!;
        Assert.False(disabled.IsEnabled);
        Assert.Equal("Keep me", disabled.Notes);
        Assert.Equal(pool.StartAddress, disabled.StartAddress);
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsJsonAsync("/api/v1/mac-pools", Request(blockId))).StatusCode);

        var cleared = await client.PatchAsJsonAsync($"/api/v1/mac-pools/{pool.Id}", new { name = "Renamed", notes = (string?)null });
        var result = (await cleared.Content.ReadFromJsonAsync<MacPoolResponse>())!;
        Assert.Equal("Renamed", result.Name);
        Assert.Null(result.Notes);
        Assert.False(result.IsEnabled);
        var enabled = await client.PatchAsJsonAsync($"/api/v1/mac-pools/{pool.Id}", new { isEnabled = true });
        Assert.True((await enabled.Content.ReadFromJsonAsync<MacPoolResponse>())!.IsEnabled);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PatchAsJsonAsync($"/api/v1/mac-pools/{Guid.NewGuid()}", new { isEnabled = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/mac-pools/{Guid.NewGuid()}")).StatusCode);
    }

    [PostgresFact]
    public async Task ExhaustedCursor_ReportsZeroAndMetadataPatchPreservesIt()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = factory.CreateAdminClient();
        var pool = await CreatePoolAsync(client, Request(await CreateBlockAsync(client)));
        await using var context = database.CreateContext();
        await context.MacPools.Where(value => value.Id == pool.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(value => value.NextValue, value => value.EndValue + 1));
        var patched = await client.PatchAsJsonAsync($"/api/v1/mac-pools/{pool.Id}", new { name = "Exhausted" });
        var result = (await patched.Content.ReadFromJsonAsync<MacPoolResponse>())!;
        Assert.Null(result.NextAddress);
        Assert.Equal(0, result.RemainingCount);
        Assert.Equal(256, result.AllocatedCount);

        var rewind = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"MacPools\" SET \"NextValue\" = \"StartValue\" WHERE \"Id\" = {pool.Id}"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, rewind.SqlState);
        var resize = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"MacPools\" SET \"EndValue\" = \"EndValue\" + 1 WHERE \"Id\" = {pool.Id}"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, resize.SqlState);
    }

    [PostgresFact]
    public async Task Database_RejectsOutOfBoundsOrForgedParentBounds()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = factory.CreateAdminClient();
        var blockId = await CreateBlockAsync(client);
        await using var context = database.CreateContext();
        var block = await context.AddressBlocks.SingleAsync();
        var invalidPool = new MacPool
        {
            Id = Guid.NewGuid(), AddressBlockId = blockId,
            AddressBlockStartValue = block.StartValue, AddressBlockEndValue = block.EndValue,
            Name = "Outside", StartValue = block.EndValue, EndValue = block.EndValue + 1,
            NextValue = block.EndValue, CreatedAt = DateTimeOffset.UtcNow
        };
        context.MacPools.Add(invalidPool);
        var outside = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal("CK_MacPools_Contained", Assert.IsType<PostgresException>(outside.InnerException).ConstraintName);
        context.ChangeTracker.Clear();
        invalidPool.AddressBlockEndValue = block.EndValue + 1;
        context.MacPools.Add(invalidPool);
        var forged = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(forged.InnerException).SqlState);
    }

    private static CreateMacPoolRequest Request(Guid blockId) =>
        new(blockId, "Factory A", "00:11:22:00:00:00", "00:11:22:00:00:FF");

    private static async Task<Guid> CreateBlockAsync(HttpClient client, string prefix = "00:11:22:00:00:00")
    {
        var response = await client.PostAsJsonAsync("/api/v1/address-blocks",
            new CreateAddressBlockRequest("Test block", prefix, 24, "TEST", null));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AddressBlockResponse>())!.Id;
    }

    private static async Task<MacPoolResponse> CreatePoolAsync(HttpClient client, CreateMacPoolRequest request)
    {
        var response = await client.PostAsJsonAsync("/api/v1/mac-pools", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MacPoolResponse>())!;
    }
}
