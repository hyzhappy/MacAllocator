using System.Net;
using System.Net.Http.Json;
using MacAllocator.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace MacAllocator.Tests;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string AdminKey = "test-only-admin-key-with-at-least-32-characters";
    public string? ConnectionString { get; init; }
    public string? ConfiguredAdminKey { get; init; } = AdminKey;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:MacAllocator"] = ConnectionString ??
                    "Host=127.0.0.1;Port=1;Database=unavailable;Username=test;Timeout=1;Pooling=false",
                ["Authentication:AdminApiKey"] = ConfiguredAdminKey
            }));
    }

    public HttpClient CreateAdminClient()
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add("X-Admin-Key", AdminKey);
        return client;
    }
}

public sealed class ApiTests
{
    [Theory]
    [InlineData("POST", "/api/v1/address-blocks")]
    [InlineData("GET", "/api/v1/address-blocks")]
    [InlineData("GET", "/api/v1/address-blocks/00000000-0000-0000-0000-000000000001")]
    public async Task AddressBlockEndpoints_RejectUnauthenticatedRequests(string method, string path)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    [InlineData("a-different-key-with-at-least-32-characters")]
    public async Task MissingShortOrIncorrectAdminConfiguration_DeniesAccess(string? configuredKey)
    {
        await using var factory = new ApiFactory { ConfiguredAdminKey = configuredKey };
        using var client = factory.CreateAdminClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/address-blocks")).StatusCode);
    }

    [Theory]
    [InlineData("02:11:22:00:00:00", 24)]
    [InlineData("00:11:22:00:00:01", 24)]
    [InlineData("00:11:22:00:00:00", 32)]
    public async Task CreateAddressBlock_RejectsInvalidPrefixBeforeConnectingToDatabase(string prefix, int length)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        var response = await client.PostAsJsonAsync("/api/v1/address-blocks",
            new CreateAddressBlockRequest("Test", prefix, length, "TEST", null));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task DatabaseUnavailable_Returns503WithoutProviderDetails()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        var response = await client.GetAsync("/api/v1/address-blocks");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("database_unavailable", body);
        Assert.DoesNotContain("Username", body);
    }

    [Fact]
    public async Task Production_DoesNotExposeOpenApi()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task Readiness_UnavailableDatabaseReturns503WhileLivenessRemainsHealthy()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateAdminClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }
}
