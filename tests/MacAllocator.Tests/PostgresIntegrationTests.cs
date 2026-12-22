using System.Net;
using System.Net.Http.Json;
using MacAllocator.Contracts;
using MacAllocator.Domain;
using MacAllocator.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace MacAllocator.Tests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MACALLOCATOR_TEST_CONNECTION")))
        {
            Skip = "Set MACALLOCATOR_TEST_CONNECTION to a dedicated PostgreSQL test database. See README.md.";
        }
    }
}

public sealed class PostgresIntegrationTests
{
    [PostgresFact]
    public async Task CreateAddressBlock_PersistsAndCanBeReadByAnotherHost()
    {
        await using var database = await TestDatabase.CreateAsync();
        Guid id;
        await using (var factory = new ApiFactory { ConnectionString = database.ConnectionString })
        {
            using var client = factory.CreateAdminClient();
            var response = await client.PostAsJsonAsync("/api/v1/address-blocks", Request("00:11:22:AB:C0:00", 36));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = (await response.Content.ReadFromJsonAsync<AddressBlockResponse>())!;
            id = created.Id;
            Assert.Equal(4096, created.Capacity);
            Assert.Equal("00:11:22:AB:CF:FF", created.EndAddress);
            Assert.Equal($"/api/v1/address-blocks/{id}", response.Headers.Location?.OriginalString);
        }

        await using var restartedFactory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var restartedClient = restartedFactory.CreateAdminClient();
        var persisted = await restartedClient.GetFromJsonAsync<AddressBlockResponse>($"/api/v1/address-blocks/{id}");
        Assert.Equal(id, persisted!.Id);
        var list = await restartedClient.GetFromJsonAsync<AddressBlockResponse[]>("/api/v1/address-blocks");
        Assert.Single(list!);
    }

    [PostgresFact]
    public async Task ConcurrentDuplicateBlocks_OnlyOneSucceeds()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = factory.CreateAdminClient();
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            client.PostAsJsonAsync("/api/v1/address-blocks", Request("00:11:22:00:00:00", 24))));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Equal(7, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        foreach (var response in responses.Where(response => response.StatusCode == HttpStatusCode.Conflict))
        {
            Assert.Contains("address_block_overlap", await response.Content.ReadAsStringAsync());
        }

        var list = await client.GetFromJsonAsync<AddressBlockResponse[]>("/api/v1/address-blocks");
        Assert.Single(list!);
    }

    [PostgresFact]
    public async Task ContainingAndContainedBlocks_ConflictInBothInsertionOrders()
    {
        var parent = Request("00:11:22:00:00:00", 24);
        var child = Request("00:11:22:AB:C0:00", 36);
        foreach (var (first, second) in new[] { (parent, child), (child, parent) })
        {
            await using var database = await TestDatabase.CreateAsync();
            await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
            using var client = factory.CreateAdminClient();
            Assert.Equal(HttpStatusCode.Created,
                (await client.PostAsJsonAsync("/api/v1/address-blocks", first)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict,
                (await client.PostAsJsonAsync("/api/v1/address-blocks", second)).StatusCode);
        }
    }

    [PostgresFact]
    public async Task AdjacentBlocks_DoNotConflict()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = factory.CreateAdminClient();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/address-blocks",
            Request("00:11:22:AB:C0:00", 36))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/address-blocks",
            Request("00:11:22:AB:D0:00", 36))).StatusCode);
        var list = await client.GetFromJsonAsync<AddressBlockResponse[]>("/api/v1/address-blocks");
        Assert.Equal(2, list!.Length);
    }

    [PostgresFact]
    public async Task DatabaseConstraints_RejectLocalAddressEvenWhenApiIsBypassed()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        context.AddressBlocks.Add(new IeeeAddressBlock
        {
            Id = Guid.NewGuid(), Name = "Invalid local block", PrefixLength = 24,
            StartValue = 0x021122000000, EndValue = 0x021122FFFFFF,
            RegistrationNumber = "TEST", CreatedAt = DateTimeOffset.UtcNow
        });
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation, postgres.SqlState);
        Assert.Equal("CK_IeeeAddressBlocks_Unicast", postgres.ConstraintName);
    }

    private static CreateAddressBlockRequest Request(string prefix, int length) =>
        new("Test block", prefix, length, "TEST-REGISTRATION", null);
}

internal sealed class TestDatabase : IAsyncDisposable
{
    private readonly string schema = "test_" + Guid.NewGuid().ToString("N");
    private readonly string baseConnectionString = Environment.GetEnvironmentVariable("MACALLOCATOR_TEST_CONNECTION")!;
    public string ConnectionString { get; }

    private TestDatabase()
    {
        var builder = new NpgsqlConnectionStringBuilder(baseConnectionString) { SearchPath = schema, Pooling = false };
        ConnectionString = builder.ConnectionString;
    }

    public static async Task<TestDatabase> CreateAsync(bool applyMigrations = true)
    {
        var database = new TestDatabase();
        try
        {
            await using var connection = new NpgsqlConnection(database.baseConnectionString);
            await connection.OpenAsync();
            // schema is generated internally from a fixed prefix and GUID; never from user input.
            await using var command = new NpgsqlCommand($"CREATE SCHEMA \"{database.schema}\"", connection);
            await command.ExecuteNonQueryAsync();
            await using var context = database.CreateContext();
            if (applyMigrations)
            {
                await context.Database.MigrateAsync();
            }
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    public MacAllocatorDbContext CreateContext() => new(
        new DbContextOptionsBuilder<MacAllocatorDbContext>().UseNpgsql(ConnectionString).Options);

    public async ValueTask DisposeAsync()
    {
        await using var connection = new NpgsqlConnection(baseConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE", connection);
        await command.ExecuteNonQueryAsync();
    }
}
