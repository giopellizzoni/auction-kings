using System.Text.Json;
using AuctionKings.Infrastructure.Outbox;
using AuctionKings.Shared.Common;

namespace AuctionKings.Infrastructure.Persistence;

public sealed class OutboxMessage
{
    public Guid Id { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public string Content { get; private set; } = string.Empty;
    public DateTime OccurredOn { get; private set; }
    public DateTime? ProcessedAt { get; private set; }
    public int RetryCount { get; private set; }
    public bool Failed { get; private set; }

    /// <summary>Earliest time of the next delivery attempt; <c>null</c> until an attempt fails.</summary>
    public DateTime? NextAttemptAt { get; private set; }

    private OutboxMessage() { }

    public static OutboxMessage Create(IDomainEvent domainEvent)
    {
        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = domainEvent.GetType().FullName!,
            Content = JsonSerializer.Serialize(domainEvent, domainEvent.GetType()),
            OccurredOn = domainEvent.OccurredOn,
        };
    }

    public void MarkAsProcessed(DateTime processedAt) => ProcessedAt = processedAt;

    /// <summary>Counts a failed delivery attempt and backs off before the next one.</summary>
    public void RegisterFailure(DateTime failedAt)
    {
        RetryCount++;
        NextAttemptAt = failedAt.Add(OutboxBackoff.DelayFor(RetryCount));
    }

    public void MarkAsFailed() => Failed = true;
}
