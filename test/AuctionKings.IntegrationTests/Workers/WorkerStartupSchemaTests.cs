using AuctionKings.Application;
using AuctionKings.BackgroundWorkers;
using AuctionKings.Infrastructure;
using AuctionKings.Infrastructure.Persistence;
using AuctionKings.Infrastructure.Realtime;
using AuctionKings.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AuctionKings.IntegrationTests.Workers;

/// <summary>
/// Issue #244: the worker may start before the API has migrated a new database. It has to wait for the
/// schema instead of logging an error for every query against a table that does not exist yet.
/// </summary>
[Collection("PostgreSql")]
public sealed class WorkerStartupSchemaTests(PostgreSqlFixture postgres) : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly CapturingLoggerProvider _logs = new();

    public void Dispose() => _logs.Dispose();

    [Fact]
    public async Task The_worker_waits_on_an_empty_database_and_starts_once_it_is_migrated()
    {
        using var host = BuildWorker(await postgres.CreateEmptyDatabaseAsync());

        var starting = host.StartAsync();
        await Task.Delay(TimeSpan.FromSeconds(5));
        Assert.False(starting.IsCompleted, "The worker started without a schema.");

        await DatabaseMigrator.MigrateDatabaseAsync(host.Services);
        await starting.WaitAsync(Timeout);
        // Long enough for every worker to run its first cycle against the migrated schema.
        await Task.Delay(TimeSpan.FromSeconds(3));
        await host.StopAsync();

        Assert.Empty(_logs.Errors);
    }

    [Fact]
    public async Task Stopping_the_worker_while_it_waits_ends_cleanly()
    {
        using var host = BuildWorker(await postgres.CreateEmptyDatabaseAsync());
        var running = host.RunAsync();
        await Task.Delay(TimeSpan.FromSeconds(2));

        // What SIGTERM does to the real process.
        host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        await running.WaitAsync(Timeout);

        Assert.Empty(_logs.Errors);
    }

    [Fact]
    public async Task The_worker_keeps_waiting_with_a_warning_while_the_database_is_unreachable()
    {
        using var host = BuildWorker("Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=2");
        var running = host.RunAsync();
        await Task.Delay(TimeSpan.FromSeconds(8));
        Assert.False(running.IsCompleted, "The worker process gave up.");

        host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        await running.WaitAsync(Timeout);

        Assert.Contains(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("not reachable"));
        Assert.Empty(_logs.Errors);
    }

    /// <summary>The registrations of the worker's Program.cs.</summary>
    private IHost BuildWorker(string connectionString)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString,
            // Nothing publishes in these tests, so neither Redis nor SQS is ever contacted.
            ["ConnectionStrings:Redis"] = "localhost:1,abortConnect=false",
            ["AWS:SQS:ServiceURL"] = "http://localhost:1",
            ["AWS:SQS:BidQueueUrl"] = "http://localhost:1/000000000000/bids",
        });
        builder.Logging.AddProvider(_logs);

        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddWorkerOptions(builder.Configuration);
        builder.Services.AddRealtimeStreamPublisher();
        builder.Services.AddBackgroundWorkers();

        return builder.Build();
    }
}
