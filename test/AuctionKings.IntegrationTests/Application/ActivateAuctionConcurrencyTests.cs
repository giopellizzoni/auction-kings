using AuctionKings.Application.Abstractions;
using AuctionKings.Application.Auctions.Commands.ActivateAuction;
using AuctionKings.Domain.Aggregates;
using AuctionKings.Domain.Enums;
using AuctionKings.Domain.Errors;
using AuctionKings.Domain.Events;
using AuctionKings.Domain.ValueObjects;
using AuctionKings.Infrastructure.Persistence;
using AuctionKings.Infrastructure.Repositories;
using AuctionKings.IntegrationTests.Infrastructure;
using AuctionKings.Shared.Common;
using Microsoft.EntityFrameworkCore;

namespace AuctionKings.IntegrationTests.Application;

[Collection("PostgreSql")]
public sealed class ActivateAuctionConcurrencyTests
{
    private readonly PostgreSqlFixture _fixture;

    public ActivateAuctionConcurrencyTests(PostgreSqlFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task ActivateAuction_CancelledBetweenReadAndCommit_ShouldStayCancelledWithoutActivationEvent()
    {
        var auction = await SeedPendingAuctionAsync();
        await using var context = _fixture.CreateDbContext();
        var handler = CreateHandler(context, auction.StartTime.AddMinutes(1), beforeFirstCommit: () => CancelAsync(auction.Id));

        var result = await handler.Handle(new ActivateAuctionCommand(auction.Id), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(DomainErrors.Auction.ConcurrencyConflict, result.Error);
        Assert.Equal(AuctionStatus.Cancelled, await GetStatusAsync(auction.Id));
        Assert.False(await HasActivationEventAsync(auction.Id));
    }

    [Fact]
    public async Task ActivateAuction_AfterAConflictInTheSameContext_ShouldStillActivateTheNextAuction()
    {
        var conflicted = await SeedPendingAuctionAsync();
        var next = await SeedPendingAuctionAsync();
        await using var context = _fixture.CreateDbContext();
        var handler = CreateHandler(context, next.StartTime.AddMinutes(1), beforeFirstCommit: () => CancelAsync(conflicted.Id));

        // The worker logs whatever the first command does and moves on, keeping the same context.
        await Record.ExceptionAsync(
            () => handler.Handle(new ActivateAuctionCommand(conflicted.Id), CancellationToken.None));
        var result = await handler.Handle(new ActivateAuctionCommand(next.Id), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(AuctionStatus.Active, await GetStatusAsync(next.Id));
        Assert.True(await HasActivationEventAsync(next.Id));
        Assert.False(await HasActivationEventAsync(conflicted.Id));
    }

    [Fact]
    public async Task ActivateAuction_CancelledAfterBeingListed_ShouldReadTheCurrentState()
    {
        var auction = await SeedPendingAuctionAsync();
        var now = auction.StartTime.AddMinutes(1);
        await using var context = _fixture.CreateDbContext();
        var listed = await new AuctionRepository(context).GetPendingAuctionsToActivateAsync(now, int.MaxValue);
        Assert.Contains(listed, a => a.Id == auction.Id);

        await CancelAsync(auction.Id);
        var result = await CreateHandler(context, now)
            .Handle(new ActivateAuctionCommand(auction.Id), CancellationToken.None);

        // NotActive (not ConcurrencyConflict): the handler saw the cancellation instead of a stale copy.
        Assert.True(result.IsFailure);
        Assert.Equal(DomainErrors.Auction.NotActive, result.Error);
        Assert.Equal(AuctionStatus.Cancelled, await GetStatusAsync(auction.Id));
        Assert.False(await HasActivationEventAsync(auction.Id));
    }

    private static ActivateAuctionCommandHandler CreateHandler(
        AuctionDbContext context,
        DateTime now,
        Func<Task>? beforeFirstCommit = null)
    {
        IUnitOfWork unitOfWork = new UnitOfWork(context);
        if (beforeFirstCommit is not null)
        {
            unitOfWork = new InterferingUnitOfWork(unitOfWork, beforeFirstCommit);
        }

        return new ActivateAuctionCommandHandler(
            new AuctionRepository(context),
            unitOfWork,
            new FixedClock(now),
            new NoOpCacheInvalidationService());
    }

    private async Task<Auction> SeedPendingAuctionAsync()
    {
        await using var context = _fixture.CreateDbContext();
        var auction = Auction.Create(
            "Activation Concurrency Auction",
            "Integration test for activation conflicts",
            new Money(100m, "USD"),
            DateTime.UtcNow.AddHours(1),
            AuctionDuration.FromDays(1),
            Guid.NewGuid()
        ).Value;
        await context.Auctions.AddAsync(auction);
        await context.SaveChangesAsync();
        return auction;
    }

    private async Task CancelAsync(Guid auctionId)
    {
        await using var context = _fixture.CreateDbContext();
        var repository = new AuctionRepository(context);
        var auction = await repository.GetByIdAsync(auctionId);
        Assert.NotNull(auction);
        Assert.True(auction.Cancel(DateTime.UtcNow).IsSuccess);
        await repository.UpdateAsync(auction);
        await new UnitOfWork(context).CommitAsync();
    }

    private async Task<AuctionStatus> GetStatusAsync(Guid auctionId)
    {
        await using var context = _fixture.CreateDbContext();
        return await context.Auctions.Where(a => a.Id == auctionId).Select(a => a.Status).SingleAsync();
    }

    private async Task<bool> HasActivationEventAsync(Guid auctionId)
    {
        await using var context = _fixture.CreateDbContext();
        var activatedType = typeof(AuctionActivatedEvent).FullName;
        var contents = await context.OutboxMessages
            .Where(m => m.Type == activatedType)
            .Select(m => m.Content)
            .ToListAsync();
        return contents.Any(c => c.Contains(auctionId.ToString()));
    }

    private sealed class InterferingUnitOfWork(IUnitOfWork inner, Func<Task> beforeFirstCommit) : IUnitOfWork
    {
        private Func<Task>? _pending = beforeFirstCommit;

        public async Task<int> CommitAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _pending, null) is { } interfere)
            {
                await interfere();
            }

            return await inner.CommitAsync(cancellationToken);
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            inner.SaveChangesAsync(cancellationToken);

        public void ClearTracking() => inner.ClearTracking();
    }

    private sealed class FixedClock(DateTime now) : IDateTimeProvider
    {
        public DateTime UtcNow => now;
    }

    private sealed class NoOpCacheInvalidationService : ICacheInvalidationService
    {
        public Task InvalidateAuctionAsync(Guid auctionId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task InvalidateActiveListingsAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task InvalidateUserBidsAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
