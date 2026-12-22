using Microsoft.AspNetCore.Diagnostics;
using Npgsql;

namespace MacAllocator.Persistence;

public sealed class DatabaseExceptionHandler(ILogger<DatabaseExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // EF can wrap transient Npgsql errors in InvalidOperationException or DbUpdateException.
        Exception? databaseException = exception;
        while (databaseException is not null && databaseException is not NpgsqlException)
        {
            databaseException = databaseException.InnerException;
        }

        if (databaseException is null)
        {
            return false;
        }

        logger.LogError("Database request failed ({ExceptionType}); trace {TraceId}.",
            databaseException.GetType().Name, httpContext.TraceIdentifier);
        await Results.Problem(statusCode: 503, title: "Database unavailable.",
            detail: "Verify PostgreSQL connectivity and apply the database migrations.",
            extensions: new Dictionary<string, object?> { ["code"] = "database_unavailable" })
            .ExecuteAsync(httpContext);
        return true;
    }
}
