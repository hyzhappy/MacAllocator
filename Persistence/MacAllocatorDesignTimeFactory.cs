using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MacAllocator.Persistence;

public sealed class MacAllocatorDesignTimeFactory : IDesignTimeDbContextFactory<MacAllocatorDbContext>
{
    public MacAllocatorDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets<MacAllocatorDbContext>(optional: true)
            .AddEnvironmentVariables()
            .Build();
        // Generating migrations does not connect to a server.
        var connectionString = configuration.GetConnectionString("MacAllocator") ??
            "Host=localhost;Database=macallocator;Username=macallocator";
        return new MacAllocatorDbContext(new DbContextOptionsBuilder<MacAllocatorDbContext>()
            .UseNpgsql(connectionString).Options);
    }
}
