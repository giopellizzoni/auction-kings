namespace AuctionKings.Infrastructure.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public int PollingIntervalSeconds { get; init; } = 1;
    public int BatchSize { get; init; } = 20;

    /// <summary>
    /// Attempts before a message is marked failed. With <see cref="OutboxBackoff"/> the default spans about
    /// 13 minutes of an outage.
    /// </summary>
    public int MaxRetries { get; init; } = 10;
}
