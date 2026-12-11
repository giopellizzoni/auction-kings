using AuctionKings.Domain.Events;
using AuctionKings.Infrastructure.Outbox;
using AuctionKings.Infrastructure.Persistence;

namespace AuctionKings.UnitTests.Infrastructure;

public sealed class OutboxBackoffTests
{
    private static readonly DateTime Now = new(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(8, 256)]
    [InlineData(9, 300)] // 512 s, capped at 5 minutes
    [InlineData(10, 300)]
    [InlineData(int.MaxValue, 300)]
    public void OutboxBackoff_ShouldDoubleWithEachFailureUpToFiveMinutes(int retryCount, int expectedSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), OutboxBackoff.DelayFor(retryCount));
    }

    [Fact]
    public void OutboxMessage_RegisterFailure_ShouldCountTheAttemptAndScheduleTheNextOne()
    {
        var message = OutboxMessage.Create(new AuctionActivatedEvent(Guid.NewGuid(), Now));
        Assert.Null(message.NextAttemptAt);

        message.RegisterFailure(Now);
        message.RegisterFailure(Now.AddSeconds(2));

        Assert.Equal(2, message.RetryCount);
        Assert.Equal(Now.AddSeconds(6), message.NextAttemptAt);
        Assert.False(message.Failed);
    }

    [Fact]
    public void OutboxOptions_ByDefault_ShouldAllowTenAttempts()
    {
        Assert.Equal(10, new OutboxOptions().MaxRetries);
    }
}
