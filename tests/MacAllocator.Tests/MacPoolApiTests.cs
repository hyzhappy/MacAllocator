using System.Net;
using System.Net.Http.Json;
using System.Text;
using MacAllocator.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace MacAllocator.Tests;

public sealed class MacPoolApiTests
{
    [Theory]
    [InlineData("POST", "/api/v1/mac-pools")]
    [InlineData("GET", "/api/v1/mac-pools")]
    [InlineData("GET", "/api/v1/mac-pools/00000000-0000-0000-0000-000000000001")]
    [InlineData("PATCH", "/api/v1/mac-pools/00000000-0000-0000-0000-000000000001")]
    public async Task MacPoolEndpoints_RequireAdministrator(string method, string path)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("00:11:22:00:00:02", "00:11:22:00:00:01")]
    [InlineData("invalid", "00:11:22:00:00:01")]
    [InlineData("00:11:22:00:00:00", null)]
    public async Task CreatePool_RejectsInvalidRangesWithoutDatabase(string? start, string? end)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        var response = await client.PostAsJsonAsync("/api/v1/mac-pools",
            new CreateMacPoolRequest(Guid.NewGuid(), "Test", start, end));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"name\":null}")]
    [InlineData("{\"name\":\"   \"}")]
    [InlineData("{\"isEnabled\":null}")]
    [InlineData("{\"isEnabled\":\"false\"}")]
    [InlineData("{\"notes\":12}")]
    [InlineData("{\"startAddress\":\"00:11:22:00:00:01\"}")]
    [InlineData("{\"addressBlockId\":\"00000000-0000-0000-0000-000000000001\"}")]
    [InlineData("{\"nextAddress\":\"00:11:22:00:00:01\"}")]
    public async Task PatchPool_RejectsInvalidOrImmutableFieldsWithoutDatabase(string body)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        var response = await client.PatchAsync($"/api/v1/mac-pools/{Guid.NewGuid()}",
            new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreatePool_ValidatesRequiredMetadata()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        var response = await client.PostAsJsonAsync("/api/v1/mac-pools",
            new CreateMacPoolRequest(Guid.Empty, " ", "00:11:22:00:00:00", "00:11:22:00:00:FF", new string('x', 2001)));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("addressBlockId", body);
        Assert.Contains("name", body);
        Assert.Contains("notes", body);
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=201")]
    [InlineData("?offset=-1")]
    public async Task ListPool_ValidatesPagination(string query)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/mac-pools" + query)).StatusCode);
    }
}
