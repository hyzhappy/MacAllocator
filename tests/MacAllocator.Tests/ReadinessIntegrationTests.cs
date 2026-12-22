using System.Net;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MacAllocator.Tests;

public sealed class ReadinessIntegrationTests
{
    [PostgresFact]
    public async Task Readiness_RequiresBothDatabaseConnectivityAndAppliedMigrations()
    {
        await using var database = await TestDatabase.CreateAsync(applyMigrations: false);
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = factory.CreateAdminClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
        await using var context = database.CreateContext();
        await context.Database.MigrateAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }
}
