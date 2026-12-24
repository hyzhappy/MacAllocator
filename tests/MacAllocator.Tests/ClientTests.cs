using System.Net;
using MacAllocator.Client;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace MacAllocator.Tests;

public sealed class ClientTests
{
    private static HttpClient CreateHttpClient(ApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    [Fact]
    public async Task AuthenticationAndHealth_PropagateServerErrorsAndKeepSharedHttpClientIsolated()
    {
        await using var factory = new ApiFactory();
        using var http = CreateHttpClient(factory);
        using (var client = new MacAllocatorClient(http, ApiFactory.AdminKey))
        {
            Assert.True(await client.IsAliveAsync());
            Assert.False(await client.IsReadyAsync());
            var unavailable = await Assert.ThrowsAsync<MacAllocatorApiException>(() => client.GetMacPoolsAsync());
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            Assert.Equal("database_unavailable", unavailable.Code);
            var invalid = await Assert.ThrowsAsync<MacAllocatorApiException>(() => client.GetAddressBlocksAsync(limit: 201));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Contains("pagination", invalid.Errors.Keys);
        }

        Assert.False(http.DefaultRequestHeaders.Contains("X-Admin-Key"));
        using var wrong = new MacAllocatorClient(http, "wrong-test-key-at-least-32-characters");
        var error = await Assert.ThrowsAsync<MacAllocatorApiException>(() => wrong.GetMacPoolsAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task Send_UsesBasePathEncodesFiltersAndOmitsCredentialsFromHealthRequests()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.Equal("/mac/health/ready", request.RequestUri!.AbsolutePath);
                Assert.False(request.Headers.Contains("X-Admin-Key"));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Healthy") };
            }

            Assert.Equal("/mac/api/v1/assignments?offset=3&limit=5&deviceSerial=A%2BB%20%26%23%3F",
                request.RequestUri!.PathAndQuery);
            Assert.Equal(ApiFactory.AdminKey, request.Headers.GetValues("X-Admin-Key").Single());
            Assert.False(request.Headers.Contains("Idempotency-Key"));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        })) { BaseAddress = new Uri("https://example.test/mac") };
        using var client = new MacAllocatorClient(http, ApiFactory.AdminKey);
        Assert.True(await client.IsReadyAsync());
        Assert.Empty(await client.GetAssignmentsAsync("A+B &#?", offset: 3, limit: 5));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task BadResponses_DoNotReturnPartialModelsOrRepeatPermanentWrites()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.Equal("client-retry-1", request.Headers.GetValues("Idempotency-Key").Single());
                return new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>gateway error</html>") };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        })) { BaseAddress = new Uri("https://example.test/") };
        using var client = new MacAllocatorClient(http, ApiFactory.AdminKey);
        var error = await Assert.ThrowsAsync<MacAllocatorApiException>(() =>
            client.AllocateAsync(Guid.NewGuid(), "TEST", 0, "client-retry-1"));
        Assert.Equal(HttpStatusCode.BadGateway, error.StatusCode);
        Assert.DoesNotContain("html", error.Message);
        Assert.Equal(1, calls);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetMacPoolAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task InvalidArgumentsAndCancellation_DoNotSendRequests()
    {
        Assert.Throws<ArgumentException>(() => new MacAllocatorClient("http://remote.example", ApiFactory.AdminKey));
        using var http = new HttpClient(new Handler(_ => throw new InvalidOperationException("Unexpected request")))
        {
            BaseAddress = new Uri("http://localhost:5058/")
        };
        using var client = new MacAllocatorClient(http, ApiFactory.AdminKey);
        await Assert.ThrowsAsync<ArgumentException>(() => client.AllocateAsync(Guid.NewGuid(), "SN", 0, "bad key"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.AllocateAsync(Guid.NewGuid(), [], "key"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpdateMacPoolAsync(Guid.NewGuid(), new()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetMacPoolsAsync(cancellationToken: new CancellationToken(true)));
    }

    [Fact]
    public async Task RemoteHttp_RequiresExplicitOptInForEachClient()
    {
        const string url = "http://192.0.2.10:8088/mac";
        using var direct = new MacAllocatorClient(url, ApiFactory.AdminKey,
            allowInsecureHttp: true, timeout: TimeSpan.FromSeconds(5));
        using var secure = new MacAllocatorClient("https://example.test", ApiFactory.AdminKey, TimeSpan.FromSeconds(5));
        using var local = new MacAllocatorClient("http://127.0.0.1:15058", ApiFactory.AdminKey);
        Assert.Throws<ArgumentException>(() => new MacAllocatorClient(url, ApiFactory.AdminKey));
        Assert.Throws<ArgumentException>(() => new MacAllocatorClient(url, ApiFactory.AdminKey, allowInsecureHttp: false));

        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal(url + "/api/v1/mac-pools?offset=0&limit=50", request.RequestUri!.AbsoluteUri);
            Assert.Equal(ApiFactory.AdminKey, request.Headers.GetValues("X-Admin-Key").Single());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        })) { BaseAddress = new Uri(url) };
        Assert.Throws<ArgumentException>(() => new MacAllocatorClient(http, ApiFactory.AdminKey));
        using var client = new MacAllocatorClient(http, ApiFactory.AdminKey, allowInsecureHttp: true);
        Assert.Empty(await client.GetMacPoolsAsync());
    }

    [Theory]
    [InlineData("ftp://example.test/")]
    [InlineData("http://user@example.test/")]
    [InlineData("http://example.test/?query=1")]
    [InlineData("http://example.test/#section")]
    public void RemoteHttp_StillRejectsInvalidRoots(string url)
    {
        Assert.Throws<ArgumentException>(() => new MacAllocatorClient(url, ApiFactory.AdminKey, allowInsecureHttp: true));
    }

    [PostgresFact]
    public async Task ClientWorkflow_CreatesResourcesUpdatesMetadataAndReplaysPermanentAllocations()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var http = CreateHttpClient(factory);
        using var client = new MacAllocatorClient(http, ApiFactory.AdminKey);
        Assert.True(await client.IsReadyAsync());

        var block = await client.CreateAddressBlockAsync(new()
        {
            Name = "测试地址块", Prefix = "00:11:22:00:00:00", PrefixLength = 24, RegistrationNumber = "TEST"
        });
        Assert.Equal("MA-L", (await client.GetAddressBlockAsync(block.Id)).BlockType);
        Assert.Equal(block.Id, Assert.Single(await client.GetAddressBlocksAsync()).Id);
        var pool = await client.CreateMacPoolAsync(new()
        {
            AddressBlockId = block.Id, Name = "测试地址池", Notes = "keep me",
            StartAddress = block.StartAddress, EndAddress = "00:11:22:00:00:02"
        });
        Assert.Equal(3, pool.Capacity);
        Assert.Equal(pool.Id, Assert.Single(await client.GetMacPoolsAsync(block.Id, isEnabled: true)).Id);
        var disabled = await client.UpdateMacPoolAsync(pool.Id, new() { IsEnabled = false });
        Assert.False(disabled.IsEnabled);
        Assert.Equal("keep me", disabled.Notes);
        Assert.Empty(await client.GetMacPoolsAsync(block.Id, isEnabled: true));
        var enabled = await client.UpdateMacPoolAsync(pool.Id, new() { Name = "A", IsEnabled = true, Notes = null });
        Assert.Null(enabled.Notes);
        Assert.Equal("A", enabled.Name);

        const string serial = "测试 A+B/1 & 2";
        DeviceInterface[] devices = [new(serial, 1), new(serial, 0)];
        var allocation = await client.AllocateAsync(pool.Id, devices, "batch-1");
        var replay = await client.AllocateAsync(pool.Id, devices, "batch-1");
        Assert.False(allocation.ReusedExisting);
        Assert.Equal(allocation.AllocationId, replay.AllocationId);
        Assert.Equal(allocation.CreatedAt, replay.CreatedAt);
        Assert.Equal(new[] { 1, 0 }, replay.Assignments.Select(a => a.InterfaceIndex));
        Assert.Equal(block.StartAddress, replay.Assignments[0].Mac);
        Assert.Equal(2, (await client.GetAllocationAsync(allocation.AllocationId)).Assignments.Count);
        Assert.Equal(2, (await client.GetAssignmentsAsync(serial, pool.Id)).Count);
        Assert.Equal(serial, (await client.GetAssignmentAsync(block.StartAddress)).DeviceSerial);
        Assert.Equal(1, (await client.GetMacPoolAsync(pool.Id)).RemainingCount);
        var conflict = await Assert.ThrowsAsync<MacAllocatorApiException>(() =>
            client.AllocateAsync(pool.Id, "B", 0, "batch-1"));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("idempotency_key_conflict", conflict.Code);
        var single = await client.AllocateAsync(pool.Id, "B", 0, "batch-2");
        Assert.Equal("00:11:22:00:00:02", Assert.Single(single.Assignments).Mac);
        Assert.True((await client.AllocateAsync(pool.Id, "B", 0, "batch-3")).ReusedExisting);
        Assert.Null((await client.GetMacPoolAsync(pool.Id)).NextAddress);
        var exhausted = await Assert.ThrowsAsync<MacAllocatorApiException>(() =>
            client.AllocateAsync(pool.Id, "C", 0, "batch-4"));
        Assert.Equal("mac_pool_exhausted", exhausted.Code);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(handle(request));
    }
}
