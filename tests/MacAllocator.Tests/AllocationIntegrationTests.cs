using System.Net;
using System.Net.Http.Json;
using MacAllocator.Contracts;
using MacAllocator.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace MacAllocator.Tests;

public sealed class AllocationIntegrationTests
{
    [PostgresFact]
    public async Task AllocateBatch_AssignsConsecutiveMacsAndPersistsAcrossRestart()
    {
        await using var scenario = await AllocationScenario.CreateAsync();
        var response = await scenario.SendAsync("first", "SN1", "SN2");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var allocation = (await response.Content.ReadFromJsonAsync<AllocationResponse>())!;
        Assert.Equal($"/api/v1/allocations/{allocation.AllocationId}", response.Headers.Location!.OriginalString);
        Assert.Equal(new[] { "00:11:22:00:00:00", "00:11:22:00:00:01" }, allocation.Assignments.Select(value => value.Mac));
        Assert.False(allocation.ReusedExisting);
        var pool = await scenario.PoolAsync();
        Assert.Equal(2, pool.AllocatedCount);
        Assert.Equal(254, pool.RemainingCount);
        Assert.Equal("00:11:22:00:00:02", pool.NextAddress);

        await using var restarted = new ApiFactory { ConnectionString = scenario.Database.ConnectionString };
        using var client = restarted.CreateAdminClient();
        var persisted = await client.GetFromJsonAsync<AllocationResponse>($"/api/v1/allocations/{allocation.AllocationId}");
        Assert.Equal(allocation.Assignments.ToArray(), persisted!.Assignments.ToArray());
        var device = await client.GetFromJsonAsync<AssignmentResponse[]>("/api/v1/assignments?deviceSerial=SN2");
        Assert.Equal(allocation.Assignments[1], Assert.Single(device!));
        var mac = await client.GetFromJsonAsync<AssignmentResponse>("/api/v1/assignments/001122000001");
        Assert.Equal(allocation.Assignments[1], mac);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/allocations/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/assignments/00:11:22:00:00:FF")).StatusCode);
        var page = await client.GetFromJsonAsync<AssignmentResponse[]>($"/api/v1/assignments?poolId={scenario.PoolId}&offset=1&limit=1");
        Assert.Equal("SN2", Assert.Single(page!).DeviceSerial);
        await using var context = scenario.Database.CreateContext();
        var audit = await context.AllocationRequests.SingleAsync();
        Assert.Equal("administrator", audit.ClientId);
        Assert.NotEmpty(audit.TraceId);
        Assert.Equal(64, audit.RequestHash.Length);
        Assert.Equal(2, audit.InterfaceCount);
    }

    [PostgresFact]
    public async Task ConcurrentSameIdempotencyKey_AcrossHostsProducesOneImmutableResult()
    {
        await using var scenario = await AllocationScenario.CreateAsync();
        await using var anotherHost = new ApiFactory { ConnectionString = scenario.Database.ConnectionString };
        using var anotherClient = anotherHost.CreateAdminClient();
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(index =>
            scenario.SendAsync("same-key", ["SN1", "SN2"], index % 2 == 0 ? scenario.Client : anotherClient)));
        Assert.Single(responses, value => value.StatusCode == HttpStatusCode.Created);
        Assert.Equal(9, responses.Count(value => value.StatusCode == HttpStatusCode.OK));
        var bodies = await Task.WhenAll(responses.Select(value => value.Content.ReadAsStringAsync()));
        Assert.Single(bodies.Distinct());
        Assert.Equal(2, (await scenario.PoolAsync()).AllocatedCount);
        await using var context = scenario.Database.CreateContext();
        Assert.Equal(1, await context.AllocationRequests.CountAsync());
        Assert.Equal(2, await context.MacAssignments.CountAsync());
    }

    [PostgresFact]
    public async Task Idempotency_UsesNormalizedOrderedPayloadAndRejectsChanges()
    {
        await using var scenario = await AllocationScenario.CreateAsync();
        var first = await scenario.SendAsync("stable", " SN1 ", "SN2");
        var expected = await first.Content.ReadAsStringAsync();
        Assert.Equal(expected, await (await scenario.SendAsync("stable", "SN1", "SN2")).Content.ReadAsStringAsync());
        foreach (var serials in new[] { new[] { "SN2", "SN1" }, new[] { "SN1", "SN3" } })
        {
            var conflict = await scenario.SendAsync("stable", serials);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Contains("idempotency_key_conflict", await conflict.Content.ReadAsStringAsync());
        }

        var changedPool = await scenario.SendRequestAsync("stable", new CreateAllocationRequest(Guid.NewGuid(), [new("SN1", 0), new("SN2", 0)]));
        Assert.Equal(HttpStatusCode.Conflict, changedPool.StatusCode);
        Assert.Equal(2, (await scenario.PoolAsync()).AllocatedCount);
    }

    [PostgresFact]
    public async Task ConcurrentDistinctRequests_ProduceUniqueConsecutiveAddresses()
    {
        await using var scenario = await AllocationScenario.CreateAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, 32).Select(index => scenario.SendAsync($"request-{index}", $"SN{index}")));
        Assert.All(responses, value => Assert.Equal(HttpStatusCode.Created, value.StatusCode));
        var allocations = await Task.WhenAll(responses.Select(async value => (await value.Content.ReadFromJsonAsync<AllocationResponse>())!));
        var macs = allocations.SelectMany(value => value.Assignments).Select(value =>
        {
            Assert.True(MacAddress.TryParse(value.Mac, out var parsed));
            return parsed.Value;
        }).Order().ToArray();
        Assert.Equal(Enumerable.Range(0, 32).Select(index => 0x001122000000L + index), macs);
        Assert.Equal(32, (await scenario.PoolAsync()).AllocatedCount);
    }

    [PostgresFact]
    public async Task DisabledOrExhaustedPool_RejectsNewRequestsButAllowsReplayAndExistingBindings()
    {
        await using var scenario = await AllocationScenario.CreateAsync(capacity: 2);
        var failed = await scenario.SendAsync("retryable", "SN1", "SN2", "SN3");
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Contains("mac_pool_exhausted", await failed.Content.ReadAsStringAsync());
        Assert.Equal(0, (await scenario.PoolAsync()).AllocatedCount);
        await scenario.Client.PatchAsJsonAsync($"/api/v1/mac-pools/{scenario.PoolId}", new { isEnabled = false });
        var disabled = await scenario.SendAsync("retryable", "SN1", "SN2");
        Assert.Contains("mac_pool_disabled", await disabled.Content.ReadAsStringAsync());
        await scenario.Client.PatchAsJsonAsync($"/api/v1/mac-pools/{scenario.PoolId}", new { isEnabled = true });
        // Failed requests do not reserve keys. A corrected request may reuse one.
        var first = await scenario.SendAsync("retryable", "SN1", "SN2");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstBody = await first.Content.ReadAsStringAsync();
        Assert.Null((await scenario.PoolAsync()).NextAddress);
        await scenario.Client.PatchAsJsonAsync($"/api/v1/mac-pools/{scenario.PoolId}", new { isEnabled = false });
        Assert.Equal(firstBody, await (await scenario.SendAsync("retryable", "SN1", "SN2")).Content.ReadAsStringAsync());
        var reusedResponse = await scenario.SendAsync("another-key", "SN1", "SN2");
        Assert.Equal(HttpStatusCode.OK, reusedResponse.StatusCode);
        var reused = (await reusedResponse.Content.ReadFromJsonAsync<AllocationResponse>())!;
        Assert.True(reused.ReusedExisting);
        Assert.Equal((await first.Content.ReadFromJsonAsync<AllocationResponse>())!.Assignments.ToArray(), reused.Assignments.ToArray());
        Assert.Equal(0, (await scenario.PoolAsync()).RemainingCount);
        await using var context = scenario.Database.CreateContext();
        Assert.Equal(2, await context.AllocationRequests.CountAsync());
        Assert.Equal(2, await context.MacAssignments.CountAsync());
    }

    [PostgresFact]
    public async Task PartialExistingBatch_IsRejectedWithoutConsumingCapacity()
    {
        await using var scenario = await AllocationScenario.CreateAsync();
        await scenario.SendAsync("first", "SN1");
        var mixed = await scenario.SendAsync("mixed", "SN1", "SN2");
        Assert.Equal(HttpStatusCode.Conflict, mixed.StatusCode);
        Assert.Contains("partial_device_assignment", await mixed.Content.ReadAsStringAsync());
        Assert.Equal(1, (await scenario.PoolAsync()).AllocatedCount);
        await using var context = scenario.Database.CreateContext();
        Assert.Equal(1, await context.MacAssignments.CountAsync());
        Assert.Equal(1, await context.AllocationRequests.CountAsync());
    }

    [PostgresFact]
    public async Task DeviceIdentity_IsCaseSensitiveAndAllowsMultipleInterfaces()
    {
        await using var scenario = await AllocationScenario.CreateAsync();
        var request = new CreateAllocationRequest(scenario.PoolId, [new("SN1", 0), new("SN1", 1), new("sn1", 0)]);
        var response = await scenario.SendRequestAsync("ports", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(3, (await scenario.PoolAsync()).AllocatedCount);
        var exact = await scenario.Client.GetFromJsonAsync<AssignmentResponse[]>("/api/v1/assignments?deviceSerial=SN1");
        Assert.Equal(2, exact!.Length);
    }

    [PostgresFact]
    public async Task CrossPoolRequestsForSameDevices_OneWinsAndLosingCursorRollsBack()
    {
        await using var scenario = await AllocationScenario.CreateAsync();
        var otherPool = await scenario.AddPoolAsync("00:11:22:00:01:00", "00:11:22:00:01:FF");
        var first = new CreateAllocationRequest(scenario.PoolId, [new("SN1", 0), new("SN2", 0)]);
        var second = new CreateAllocationRequest(otherPool, [new("SN2", 0), new("SN1", 0)]);
        var responses = await Task.WhenAll(scenario.SendRequestAsync("pool-a", first), scenario.SendRequestAsync("pool-b", second));
        Assert.Single(responses, value => value.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, value => value.StatusCode == HttpStatusCode.Conflict);
        await using var context = scenario.Database.CreateContext();
        var pools = await context.MacPools.OrderBy(value => value.StartValue).ToArrayAsync();
        Assert.Equal(new[] { 0L, 2L }, pools.Select(value => value.NextValue - value.StartValue).Order());
        Assert.Equal(1, await context.AllocationRequests.CountAsync());
        Assert.Equal(2, await context.MacAssignments.CountAsync());
    }

    [PostgresFact]
    public async Task DatabaseFailure_RollsBackRequestsAssignmentsAndCursor_ThenSameKeyCanRetry()
    {
        await using var scenario = await AllocationScenario.CreateAsync();
        await using var context = scenario.Database.CreateContext();
        await context.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION "FailAllocationTest"() RETURNS trigger LANGUAGE plpgsql AS $fn$
            BEGIN
                RAISE EXCEPTION 'Injected write failure' USING ERRCODE = '23514';
            END; $fn$;
            CREATE TRIGGER "TR_FailAllocationTest" BEFORE INSERT ON "AllocationItems"
            FOR EACH ROW EXECUTE FUNCTION "FailAllocationTest"();
            """);
        var failed = await scenario.SendAsync("recoverable", "SN1", "SN2");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(0, await context.AllocationRequests.CountAsync());
        Assert.Equal(0, await context.MacAssignments.CountAsync());
        Assert.Equal(0, await context.AllocationItems.CountAsync());
        Assert.Equal(0, (await scenario.PoolAsync()).AllocatedCount);
        await context.Database.ExecuteSqlRawAsync("""
            DROP TRIGGER "TR_FailAllocationTest" ON "AllocationItems";
            DROP FUNCTION "FailAllocationTest"();
            """);
        Assert.Equal(HttpStatusCode.Created, (await scenario.SendAsync("recoverable", "SN1", "SN2")).StatusCode);
    }

    [PostgresFact]
    public async Task Database_ProtectsPermanentRecordsAndPoolRange()
    {
        await using var scenario = await AllocationScenario.CreateAsync();
        await scenario.SendAsync("immutable", "SN1");
        await using var context = scenario.Database.CreateContext();
        foreach (var sql in new[]
        {
            "DELETE FROM \"AllocationItems\"", "DELETE FROM \"MacAssignments\"", "DELETE FROM \"AllocationRequests\"",
            "UPDATE \"AllocationRequests\" SET \"TraceId\" = 'changed'",
            "UPDATE \"MacAssignments\" SET \"DeviceSerial\" = 'changed'",
            "UPDATE \"AllocationItems\" SET \"Position\" = 1"
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal("CK_PermanentAllocation_Immutable", exception.ConstraintName);
        }

        var allocation = await context.AllocationRequests.SingleAsync();
        context.MacAssignments.Add(new MacAssignment
        {
            MacValue = 0x001122000100, PoolId = scenario.PoolId, OriginalAllocationId = allocation.Id,
            DeviceSerial = "OUTSIDE", InterfaceIndex = 0, CreatedAt = DateTimeOffset.UtcNow
        });
        var outside = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal("CK_MacAssignments_PoolRange", Assert.IsType<PostgresException>(outside.InnerException).ConstraintName);
    }

    [PostgresFact]
    public async Task MaximumBatch_AllocatesExactly1000Addresses()
    {
        await using var scenario = await AllocationScenario.CreateAsync(capacity: 1000);
        var request = new CreateAllocationRequest(scenario.PoolId,
            Enumerable.Range(0, 1000).Select(index => (DeviceInterfaceRequest?)new DeviceInterfaceRequest("SN", index)).ToList());
        var response = await scenario.SendRequestAsync("maximum", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<AllocationResponse>())!;
        Assert.Equal(1000, result.Assignments.Count);
        Assert.Equal(0, (await scenario.PoolAsync()).RemainingCount);
        Assert.Null((await scenario.PoolAsync()).NextAddress);
    }
}

internal sealed class AllocationScenario : IAsyncDisposable
{
    public TestDatabase Database { get; }
    private ApiFactory Factory { get; }
    public HttpClient Client { get; }
    public Guid BlockId { get; private set; }
    public Guid PoolId { get; private set; }

    private AllocationScenario(TestDatabase database)
    {
        Database = database;
        Factory = new ApiFactory { ConnectionString = database.ConnectionString };
        Client = Factory.CreateAdminClient();
    }

    public static async Task<AllocationScenario> CreateAsync(int capacity = 256)
    {
        var scenario = new AllocationScenario(await TestDatabase.CreateAsync());
        try
        {
            var block = await scenario.Client.PostAsJsonAsync("/api/v1/address-blocks",
                new CreateAddressBlockRequest("Test", "00:11:22:00:00:00", 24, "TEST", null));
            Assert.Equal(HttpStatusCode.Created, block.StatusCode);
            scenario.BlockId = (await block.Content.ReadFromJsonAsync<AddressBlockResponse>())!.Id;
            scenario.PoolId = await scenario.AddPoolAsync("00:11:22:00:00:00", new MacAddress(0x001122000000 + capacity - 1).ToString());
            return scenario;
        }
        catch
        {
            await scenario.DisposeAsync();
            throw;
        }
    }

    public async Task<Guid> AddPoolAsync(string start, string end)
    {
        var response = await Client.PostAsJsonAsync("/api/v1/mac-pools", new CreateMacPoolRequest(BlockId, "Test", start, end));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MacPoolResponse>())!.Id;
    }

    public Task<HttpResponseMessage> SendAsync(string key, params string[] serials) => SendAsync(key, serials, Client);

    public Task<HttpResponseMessage> SendAsync(string key, string[] serials, HttpClient client) =>
        SendRequestAsync(key, new CreateAllocationRequest(PoolId, serials.Select(serial => (DeviceInterfaceRequest?)new DeviceInterfaceRequest(serial, 0)).ToList()), client);

    public async Task<HttpResponseMessage> SendRequestAsync(string key, CreateAllocationRequest request, HttpClient? client = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/allocations") { Content = JsonContent.Create(request) };
        message.Headers.Add("Idempotency-Key", key);
        return await (client ?? Client).SendAsync(message);
    }

    public async Task<MacPoolResponse> PoolAsync() => (await Client.GetFromJsonAsync<MacPoolResponse>($"/api/v1/mac-pools/{PoolId}"))!;

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
        await Database.DisposeAsync();
    }
}
