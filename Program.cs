using MacAllocator.Endpoints;
using MacAllocator.Persistence;
using MacAllocator.Security;
using MacAllocator.Services;
using MacAllocator.Health;
using Microsoft.EntityFrameworkCore;

if (args.Length == 1 && args[0] == "--healthcheck")
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    try
    {
        using var response = await client.GetAsync("http://127.0.0.1:8080/health/ready");
        Environment.ExitCode = response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
    {
        Environment.ExitCode = 1;
    }

    return;
}

var builder = WebApplication.CreateBuilder(args);
// Compose secrets are individual files, with double underscores denoting configuration sections.
builder.Configuration.AddKeyPerFile("/run/secrets", optional: true);

builder.Services.AddOpenApi();
builder.Services.AddAdminPages();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DatabaseExceptionHandler>();
builder.Services.AddScoped<AllocationService>();
builder.Services.AddHealthChecks().AddCheck<PostgreSqlReadinessCheck>("postgresql");
builder.Services.AddDbContext<MacAllocatorDbContext>(options =>
{
    var connectionString = builder.Configuration.GetConnectionString("MacAllocator");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException(
            "Configure ConnectionStrings:MacAllocator using user secrets or environment variables. See README.md.");
    }

    options.UseNpgsql(connectionString);
});

var app = builder.Build();

// Schema changes are an explicit deployment step, never an implicit startup action.
if (args.Contains("--migrate-db", StringComparer.Ordinal))
{
    await using var scope = app.Services.CreateAsyncScope();
    var database = scope.ServiceProvider.GetRequiredService<MacAllocatorDbContext>();
    await database.Database.MigrateAsync();
    return;
}

app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

if (builder.Configuration.GetValue("Http:UseHttpsRedirection", true))
{
    app.UseHttpsRedirection();
}
app.UseStaticFiles();
app.UseAdminHeaders();
app.UseAuthentication();
app.UseAuthorization();
app.MapRazorPages();
app.MapAddressBlockEndpoints();
app.MapMacPoolEndpoints();
app.MapAllocationEndpoints();
app.MapGet("/health/live", () => Results.Ok(new { status = "ok" })).WithName("GetLiveness");
app.MapHealthChecks("/health/ready");

app.Run();

public partial class Program;
