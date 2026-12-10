using AuctionKings.Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AuctionKings.BackgroundWorkers;

/// <summary>
/// Holds the host's start until the database schema is up to date. The host starts hosted services one at a
/// time, so registering this first keeps every worker from querying tables that do not exist yet. The worker
/// only waits: the API applies the migrations.
/// </summary>
internal sealed partial class DatabaseSchemaGate : IHostedService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ReminderInterval = TimeSpan.FromSeconds(30);

    private readonly Func<CancellationToken, Task<bool>> _isUpToDate;
    private readonly TimeProvider _time;
    private readonly TimeSpan _pollInterval;
    private readonly ILogger<DatabaseSchemaGate> _logger;

    public DatabaseSchemaGate(IServiceProvider services, ILogger<DatabaseSchemaGate> logger)
        : this(token => DatabaseSchema.IsUpToDateAsync(services, token), TimeProvider.System, PollInterval, logger)
    {
    }

    internal DatabaseSchemaGate(
        Func<CancellationToken, Task<bool>> isUpToDate,
        TimeProvider time,
        TimeSpan pollInterval,
        ILogger<DatabaseSchemaGate> logger)
    {
        _isUpToDate = isUpToDate;
        _time = time;
        _pollInterval = pollInterval;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        long? lastWaiting = null;
        long? lastUnreachable = null;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (await _isUpToDate(cancellationToken))
                    {
                        LogReady(_logger);
                        return;
                    }

                    if (IsDue(ref lastWaiting))
                    {
                        LogWaiting(_logger);
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    if (IsDue(ref lastUnreachable))
                    {
                        // The message only: a stack trace on every reminder would bury the cause.
                        LogUnreachable(_logger, ex.Message);
                    }
                }

                await Task.Delay(_pollInterval, _time, cancellationToken);
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown while waiting (SIGTERM) is a normal end, not a failed start.
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private bool IsDue(ref long? lastLogged)
    {
        if (lastLogged is { } last && _time.GetElapsedTime(last) < ReminderInterval)
        {
            return false;
        }

        lastLogged = _time.GetTimestamp();
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Database schema is up to date; starting the workers.")]
    private static partial void LogReady(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Waiting for the database schema: the API has not applied all migrations yet.")]
    private static partial void LogWaiting(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The database is not reachable yet; trying again. {Reason}")]
    private static partial void LogUnreachable(ILogger logger, string reason);
}
