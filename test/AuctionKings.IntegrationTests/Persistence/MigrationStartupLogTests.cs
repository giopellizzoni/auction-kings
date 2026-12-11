using AuctionKings.Infrastructure.Persistence;
using AuctionKings.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace AuctionKings.IntegrationTests.Persistence;

/// <summary>Issue #244: the API's startup migration of a new database logs no error.</summary>
[Collection("PostgreSql")]
public sealed class MigrationStartupLogTests(PostgreSqlFixture postgres) : IDisposable
{
    private readonly CapturingLoggerProvider _logs = new();

    public void Dispose() => _logs.Dispose();

    [Fact]
    public async Task Migrating_an_empty_database_applies_everything_without_logging_an_error()
    {
        await using var services = Services(await postgres.CreateEmptyDatabaseAsync());

        await DatabaseMigrator.MigrateDatabaseAsync(services);
        await DatabaseMigrator.MigrateDatabaseAsync(services);

        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Empty(_logs.Errors);
    }

    [Fact]
    public async Task Migrating_still_creates_a_database_that_does_not_exist_yet()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Database = $"missing_{Guid.NewGuid():N}",
        }.ConnectionString;
        await using var services = Services(connectionString);

        await DatabaseMigrator.MigrateDatabaseAsync(services);

        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    private ServiceProvider Services(string connectionString) =>
        new ServiceCollection()
            .AddLogging(logging => logging.AddProvider(_logs))
            .AddDbContext<AuctionDbContext>(options => options
                .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(3))
                .UseSnakeCaseNamingConvention())
            .BuildServiceProvider();
}
