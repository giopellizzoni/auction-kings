using AuctionKings.Application.Abstractions;
using AuctionKings.BackgroundWorkers.Workers;
using AuctionKings.UnitTests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AuctionKings.UnitTests.Infrastructure.Workers;

public sealed class CleanupExpiredDataWorkerTests : IDisposable
{
    private readonly IDataCleanupService _cleanupService = Substitute.For<IDataCleanupService>();
    private readonly CleanupWorkerOptions _options = new()
    {
        IntervalHours = 1,
        OutboxRetentionDays = 7,
        RetryDelaySeconds = 0,
    };
    private readonly TestLogger<CleanupExpiredDataWorker> _logger = new();
    private readonly CleanupExpiredDataWorker _worker;

    public CleanupExpiredDataWorkerTests()
    {
        var scopeFactory = Substitute.For<IServiceScopeFactory>();
        var scope = Substitute.For<IServiceScope>();
        var serviceProvider = Substitute.For<IServiceProvider>();

        serviceProvider.GetService(typeof(IDataCleanupService)).Returns(_cleanupService);
        scope.ServiceProvider.Returns(serviceProvider);
        var asyncScope = new AsyncServiceScope(scope);
        scopeFactory.CreateAsyncScope().Returns(asyncScope);

        _worker = new CleanupExpiredDataWorker(
            scopeFactory,
            Options.Create(_options),
            _logger
        );
    }

    public void Dispose() => _worker.Dispose();

    [Fact]
    public async Task CleanupAsync_ShouldDeleteExpiredIdempotencyKeys()
    {
        _cleanupService.DeleteExpiredIdempotencyKeysAsync(Arg.Any<CancellationToken>()).Returns(5);
        _cleanupService.DeleteOldOutboxMessagesAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(0);

        await _worker.CleanupAsync(CancellationToken.None);

        await _cleanupService.Received(1).DeleteExpiredIdempotencyKeysAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CleanupAsync_ShouldDeleteOldOutboxMessages_WithConfiguredRetention()
    {
        _cleanupService.DeleteExpiredIdempotencyKeysAsync(Arg.Any<CancellationToken>()).Returns(0);
        _cleanupService.DeleteOldOutboxMessagesAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(12);

        await _worker.CleanupAsync(CancellationToken.None);

        await _cleanupService.Received(1).DeleteOldOutboxMessagesAsync(
            Arg.Is<TimeSpan>(t => t == TimeSpan.FromDays(_options.OutboxRetentionDays)),
            Arg.Any<CancellationToken>()
        );
    }

    [Fact]
    public void RetryDelay_DefaultsToOneMinute() => Assert.Equal(60, new CleanupWorkerOptions().RetryDelaySeconds);

    [Fact]
    public async Task ExecuteAsync_WhenCleanupFails_LogsTheErrorAndRetriesWithoutWaitingTheInterval()
    {
        // The interval stays at 1 hour: only the retry delay can bring the second attempt within the timeout.
        var retried = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _cleanupService
            .DeleteExpiredIdempotencyKeysAsync(Arg.Any<CancellationToken>())
            .Returns(
                _ => Task.FromException<int>(new InvalidOperationException("relation does not exist")),
                _ =>
                {
                    retried.TrySetResult();
                    return Task.FromResult(0);
                }
            );

        await _worker.StartAsync(CancellationToken.None);
        await retried.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await _worker.StopAsync(CancellationToken.None);

        Assert.True(_logger.HasLog(LogLevel.Error, "Cleanup failed"));
    }

    [Fact]
    public async Task ExecuteAsync_WhenStoppedDuringCleanup_EndsWithoutLoggingAnError()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _cleanupService
            .DeleteExpiredIdempotencyKeysAsync(Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                return 0;
            });

        await _worker.StartAsync(CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await _worker.StopAsync(CancellationToken.None);

        Assert.True(_worker.ExecuteTask!.IsCanceled);
        Assert.DoesNotContain(_logger.Logs, l => l.Level >= LogLevel.Error);
    }
}
