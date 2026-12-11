using AuctionKings.BackgroundWorkers;
using AuctionKings.BackgroundWorkers.Workers;
using AuctionKings.UnitTests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AuctionKings.UnitTests.Infrastructure.Workers;

public sealed class DatabaseSchemaGateTests
{
    private static readonly TimeSpan NoDelay = TimeSpan.FromMilliseconds(1);

    private readonly TestLogger<DatabaseSchemaGate> _logger = new();
    private readonly ManualTimeProvider _time = new();

    [Fact]
    public async Task StartAsync_ReturnsOnlyAfterTheSchemaIsUpToDate()
    {
        var answers = new Queue<bool>([false, false, true]);
        var gate = Gate(_ => Task.FromResult(answers.Dequeue()));

        await gate.StartAsync(CancellationToken.None);

        Assert.Empty(answers);
        Assert.DoesNotContain(_logger.Logs, l => l.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task StartAsync_WhileWaiting_RemindsAtMostEveryThirtySeconds()
    {
        // Seven checks, ten seconds apart: the reminder is due at 0 s, 30 s and 60 s.
        var checks = 0;
        var gate = Gate(_ =>
        {
            if (checks > 0)
            {
                _time.Advance(TimeSpan.FromSeconds(10));
            }

            return Task.FromResult(++checks > 7);
        });

        await gate.StartAsync(CancellationToken.None);

        Assert.Equal(3, _logger.Logs.Count(l => l.Message.Contains("Waiting for the database schema")));
    }

    [Fact]
    public async Task StartAsync_WhenTheDatabaseIsUnreachable_WarnsAndTriesAgain()
    {
        var checks = 0;
        var gate = Gate(_ => ++checks < 3
            ? Task.FromException<bool>(new TimeoutException("no route to the database"))
            : Task.FromResult(true));

        await gate.StartAsync(CancellationToken.None);

        Assert.Equal(3, checks);
        Assert.True(_logger.HasLog(LogLevel.Warning, "no route to the database"));
        Assert.DoesNotContain(_logger.Logs, l => l.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task StartAsync_WhenCancelledWhileWaiting_ReturnsWithoutFailing()
    {
        using var shutdown = new CancellationTokenSource();
        var gate = Gate(_ =>
        {
            shutdown.Cancel();
            return Task.FromResult(false);
        });

        await gate.StartAsync(shutdown.Token);

        Assert.DoesNotContain(_logger.Logs, l => l.Level >= LogLevel.Warning);
    }

    [Fact]
    public void AddBackgroundWorkers_RegistersTheSchemaGateBeforeEveryWorker()
    {
        var services = new ServiceCollection();

        services.AddBackgroundWorkers();

        // The host starts hosted services one at a time, in registration order.
        Assert.Equal(
            [
                typeof(DatabaseSchemaGate),
                typeof(OutboxProcessor),
                typeof(AuctionCloseWorker),
                typeof(AuctionActivationWorker),
                typeof(CleanupExpiredDataWorker),
            ],
            services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType));
    }

    private DatabaseSchemaGate Gate(Func<CancellationToken, Task<bool>> isUpToDate) =>
        new(isUpToDate, _time, NoDelay, _logger);

    /// <summary>Elapsed time moves only when the test says so; delays still use real timers.</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
