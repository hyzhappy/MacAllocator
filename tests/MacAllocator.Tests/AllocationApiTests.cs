using System.Net;
using System.Net.Http.Json;
using System.Text;
using MacAllocator.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace MacAllocator.Tests;

public sealed class AllocationApiTests
{
    [Theory]
    [InlineData("POST", "/api/v1/allocations")]
    [InlineData("GET", "/api/v1/allocations/00000000-0000-0000-0000-000000000001")]
    [InlineData("GET", "/api/v1/assignments")]
    [InlineData("GET", "/api/v1/assignments/00:11:22:00:00:00")]
    public async Task AllocationEndpoints_RequireAdministrator(string method, string path)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid key")]
    public async Task Allocation_RequiresValidIdempotencyKey(string? key)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        if (key is not null)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("Idempotency-Key", key);
        }

        var response = await client.PostAsJsonAsync("/api/v1/allocations", ValidRequest());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("idempotencyKey", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Allocation_RejectsLongAndRepeatedIdempotencyHeaders()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        foreach (var keys in new[] { new[] { new string('a', 129) }, new[] { "first", "second" } })
        {
            client.DefaultRequestHeaders.Remove("Idempotency-Key");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Idempotency-Key", keys);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/allocations", ValidRequest())).StatusCode);
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"interfaces\":[]}")]
    [InlineData("{\"interfaces\":[null]}")]
    [InlineData("{\"interfaces\":[{\"deviceSerial\":\"SN1\"}]}")]
    [InlineData("{\"interfaces\":[{\"deviceSerial\":\" \u0020\",\"interfaceIndex\":0}]}")]
    [InlineData("{\"interfaces\":[{\"deviceSerial\":\"SN1\",\"interfaceIndex\":-1}]}")]
    [InlineData("{\"interfaces\":[{\"deviceSerial\":\"SN1\",\"interfaceIndex\":65536}]}")]
    [InlineData("{\"interfaces\":[{\"deviceSerial\":\"SN1\",\"interfaceIndex\":0},{\"deviceSerial\":\" SN1 \",\"interfaceIndex\":0}]}")]
    [InlineData("{\"interfaces\":[{\"deviceSerial\":\"SN1\",\"interfaceIndex\":0}],\"clientId\":\"spoofed\"}")]
    public async Task Allocation_RejectsInvalidInterfacesAndUnknownFields(string body)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", "validation");
        // Supply a valid pool ID while preserving each malformed interfaces payload.
        body = body.Insert(1, $"\"poolId\":\"{Guid.NewGuid()}\"" + (body.Length > 2 ? "," : ""));
        var response = await client.PostAsync("/api/v1/allocations", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Allocation_RejectsOversizedBatchAndSerial()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", "validation");
        foreach (var request in new[]
        {
            new CreateAllocationRequest(Guid.NewGuid(), Enumerable.Range(0, 1001).Select(index => (DeviceInterfaceRequest?)new DeviceInterfaceRequest("SN", index)).ToList()),
            new CreateAllocationRequest(Guid.NewGuid(), [new DeviceInterfaceRequest(new string('s', 201), 0)]),
            new CreateAllocationRequest(Guid.NewGuid(), [new DeviceInterfaceRequest("SN\n1", 0)]),
            ValidRequest() with { PoolId = Guid.Empty }
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/allocations", request)).StatusCode);
        }
    }

    [Theory]
    [InlineData("/api/v1/assignments/invalid")]
    [InlineData("/api/v1/assignments?limit=201")]
    [InlineData("/api/v1/assignments?offset=-1")]
    [InlineData("/api/v1/assignments?deviceSerial=%20")]
    public async Task AssignmentQueries_ValidateInputsWithoutConnecting(string path)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path)).StatusCode);
    }

    private static CreateAllocationRequest ValidRequest() => new(Guid.NewGuid(), [new DeviceInterfaceRequest("SN1", 0)]);
}
