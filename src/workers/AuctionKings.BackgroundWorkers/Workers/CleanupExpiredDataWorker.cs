using AuctionKings.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuctionKings.BackgroundWorkers.Workers;

public sealed class CleanupWorkerOptions
{
    public const string SectionName = "CleanupWorker";
    public int IntervalHours { get; init; } = 1;
    public int OutboxRetentionDays { get; init; } = 7;

    /// <summary>Wait after a failed cycle, much shorter than <see cref="IntervalHours"/>.</summary>
    public int RetryDelaySeconds { get; init; } = 60;
}

public sealed partial class CleanupExpiredDataWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly CleanupWorkerOptions _options;
    private readonly ILogger<CleanupExpiredDataWorker> _logger;

    public CleanupExpiredDataWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<CleanupWorkerOptions> options,
        ILogger<CleanupExpiredDataWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromHours(_options.IntervalHours);

            try
            {
                await CleanupAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // E.g. the tables do not exist yet: the API is the one that migrates. Letting it escape stops the host.
                delay = TimeSpan.FromSeconds(_options.RetryDelaySeconds);
                LogUnexpectedLoopError(_logger, ex, _options.RetryDelaySeconds);
            }

            await Task.Delay(delay, stoppingToken);
        }
    }

    internal async Task CleanupAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var cleanup = scope.ServiceProvider.GetRequiredService<IDataCleanupService>();

        var keysDeleted = await cleanup.DeleteExpiredIdempotencyKeysAsync(cancellationToken);
        if (keysDeleted > 0)
        {
            LogIdempotencyKeysDeleted(_logger, keysDeleted);
        }

        var retention = TimeSpan.FromDays(_options.OutboxRetentionDays);
        var messagesDeleted = await cleanup.DeleteOldOutboxMessagesAsync(retention, cancellationToken);
        if (messagesDeleted > 0)
        {
            LogOutboxMessagesDeleted(_logger, messagesDeleted);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} expired idempotency key(s).")]
    private static partial void LogIdempotencyKeysDeleted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} old outbox message(s).")]
    private static partial void LogOutboxMessagesDeleted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Cleanup failed. Retrying in {Seconds} second(s).")]
    private static partial void LogUnexpectedLoopError(ILogger logger, Exception ex, int seconds);
}
