namespace AuctionKings.Infrastructure.Outbox;

/// <summary>Exponential delay between delivery attempts of an outbox message: 2^retry seconds, capped.</summary>
public static class OutboxBackoff
{
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(5);

    public static TimeSpan DelayFor(int retryCount) =>
        TimeSpan.FromSeconds(Math.Min(Math.Pow(2, retryCount), MaxDelay.TotalSeconds));
}
