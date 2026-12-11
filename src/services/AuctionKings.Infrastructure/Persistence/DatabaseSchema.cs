using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AuctionKings.Infrastructure.Persistence;

/// <summary>Reads the state of the schema without changing it: only the API migrates.</summary>
public static class DatabaseSchema
{
    /// <summary>
    /// True when every migration of this build is applied. A new database, still without the migrations
    /// history table, answers false instead of failing; an unreachable one throws.
    /// </summary>
    public static async Task<bool> IsUpToDateAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();

        // Plain ADO.NET on purpose: EF logs its own failed connections and commands as errors, and neither a
        // database that is still coming up nor a missing history table is one. to_regclass returns null for a
        // missing table instead of failing.
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT to_regclass('"__EFMigrationsHistory"') IS NOT NULL""";

        if (await command.ExecuteScalarAsync(cancellationToken) is not true)
        {
            return false;
        }

        var pending = await context.Database.GetPendingMigrationsAsync(cancellationToken);
        return !pending.Any();
    }
}
