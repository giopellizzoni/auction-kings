using AuctionKings.Domain.Aggregates;
using AuctionKings.Domain.Enums;
using AuctionKings.Domain.ValueObjects;
using AuctionKings.Infrastructure.Repositories;
using AuctionKings.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AuctionKings.IntegrationTests.Repositories;

[Collection("PostgreSql")]
public sealed class AuctionRepositoryTests
{
    private readonly PostgreSqlFixture _fixture;

    public AuctionRepositoryTests(PostgreSqlFixture fixture) => _fixture = fixture;

    private static Auction CreateSampleAuction()
    {
        return Auction.Create(
            "Vintage Watch",
            "A rare 1960s Swiss watch",
            new Money(500m, "USD"),
            DateTime.UtcNow.AddHours(1),
            AuctionDuration.FromDays(1),
            Guid.NewGuid()
        ).Value;
    }

    [Fact]
    public async Task AuctionRepository_AddAndRetrieve_ShouldWork()
    {
        await using var context = _fixture.CreateDbContext();
        var repository = new AuctionRepository(context);
        var auction = CreateSampleAuction();

        await repository.AddAsync(auction);
        await context.SaveChangesAsync();

        await using var readContext = _fixture.CreateDbContext();
        var readRepository = new AuctionRepository(readContext);
        var retrieved = await readRepository.GetByIdAsync(auction.Id);

        Assert.NotNull(retrieved);
        Assert.Equal(auction.Id, retrieved.Id);
        Assert.Equal("Vintage Watch", retrieved.Title);
        Assert.Equal(500m, retrieved.CurrentPrice.Amount);
        Assert.Equal("USD", retrieved.CurrentPrice.Currency);
    }

    [Fact]
    public async Task AuctionRepository_GetPendingAuctionsToActivate_ShouldReturnEndedPendingAuctionsSoTheyCanBeCancelled()
    {
        var now = DateTime.UtcNow;
        var endedId = await AddPendingAuctionAsync(startTime: now.AddDays(-3), endTime: now.AddHours(-1));
        var validId = await AddPendingAuctionAsync(startTime: now.AddHours(-2), endTime: now.AddHours(2));
        var futureId = await AddPendingAuctionAsync(startTime: now.AddHours(1), endTime: now.AddHours(5));

        await using var readContext = _fixture.CreateDbContext();
        var repository = new AuctionRepository(readContext);

        var due = await repository.GetPendingAuctionsToActivateAsync(now, 100);

        Assert.Contains(due, a => a.Id == endedId);
        Assert.Contains(due, a => a.Id == validId);
        Assert.DoesNotContain(due, a => a.Id == futureId);
    }

    [Fact]
    public async Task AuctionRepository_GetByIdAfterListingExpired_ShouldSeeAnExtensionCommittedMeanwhile()
    {
        // AuctionCloseWorker lists the expired auctions and closes them with the same DbContext. A bid can extend
        // EndTime between the two reads, so the listing must not leave a stale instance in the change tracker.
        var now = DateTime.UtcNow;
        await using var setupContext = _fixture.CreateDbContext();
        var auction = Auction.Create(
            "Expired Auction",
            "Extended between the listing and the close",
            new Money(500m, "USD"),
            now.AddDays(-1).AddMinutes(-1),
            AuctionDuration.FromDays(1),
            Guid.NewGuid()
        ).Value;
        await new AuctionRepository(setupContext).AddAsync(auction);
        await setupContext.SaveChangesAsync();

        await using var workerContext = _fixture.CreateDbContext();
        var workerRepository = new AuctionRepository(workerContext);
        var expired = await workerRepository.GetExpiredAuctionsAsync(now, 1000);
        Assert.Contains(expired, a => a.Id == auction.Id);

        var extendedEndTime = now.AddMinutes(4);
        await setupContext.Auctions
            .Where(a => a.Id == auction.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.EndTime, extendedEndTime));

        var reloaded = await workerRepository.GetByIdAsync(auction.Id);

        Assert.NotNull(reloaded);
        Assert.Equal(extendedEndTime, reloaded.EndTime, TimeSpan.FromMilliseconds(1));
        Assert.True(reloaded.CloseExpired(now).IsFailure);
    }

    [Fact]
    public async Task AuctionRepository_GetActiveAuctionSummaries_ShouldCountEveryBidOfEachAuction()
    {
        var withBidsId = await AddActiveAuctionWithBidsAsync(bidCount: 3);
        var withoutBidsId = await AddActiveAuctionWithBidsAsync(bidCount: 0);

        await using var readContext = _fixture.CreateDbContext();
        var summaries = await new AuctionRepository(readContext).GetActiveAuctionSummariesAsync(1, 1000);

        var withBids = Assert.Single(summaries, a => a.Id == withBidsId);
        Assert.Equal(3, withBids.BidCount); // two outbid and one winning
        Assert.Equal(130m, withBids.CurrentPrice);
        Assert.Equal("USD", withBids.Currency);
        Assert.Equal(0, Assert.Single(summaries, a => a.Id == withoutBidsId).BidCount);
        Assert.Empty(readContext.ChangeTracker.Entries());
    }

    [Fact]
    public async Task AuctionRepository_GetById_ShouldLoadOnlyTheOpenBids()
    {
        var auctionId = await AddActiveAuctionWithBidsAsync(bidCount: 5);

        await using var readContext = _fixture.CreateDbContext();
        var auction = await new AuctionRepository(readContext).GetByIdAsync(auctionId);

        Assert.NotNull(auction);
        var open = Assert.Single(auction.Bids); // the four outbid ones stay in the database
        Assert.Equal(BidStatus.Winning, open.Status);
        Assert.Equal(150m, open.Amount.Amount);
        Assert.Equal(5, await readContext.Bids.CountAsync(b => b.AuctionId == auctionId));
    }

    [Fact]
    public async Task AuctionRepository_GetDetails_ShouldCountEveryBidWithoutTrackingAnything()
    {
        var auctionId = await AddActiveAuctionWithBidsAsync(bidCount: 3);

        await using var readContext = _fixture.CreateDbContext();
        var details = await new AuctionRepository(readContext).GetDetailsAsync(auctionId);

        Assert.NotNull(details);
        Assert.Equal(auctionId, details.Id);
        Assert.Equal("Auction With Bids", details.Title);
        Assert.Equal("Listing read model", details.Description);
        Assert.Equal(130m, details.CurrentPrice);
        Assert.Equal("USD", details.Currency);
        Assert.Equal(AuctionStatus.Active, details.Status);
        Assert.Equal(TimeSpan.FromDays(1), details.EndTime - details.StartTime);
        Assert.Equal(3, details.BidCount);
        Assert.Empty(readContext.ChangeTracker.Entries());
    }

    [Fact]
    public async Task AuctionRepository_GetDetails_UnknownAuction_ShouldReturnNull()
    {
        await using var readContext = _fixture.CreateDbContext();

        Assert.Null(await new AuctionRepository(readContext).GetDetailsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Migrations_ShouldIndexBidsByAuctionAndStatus()
    {
        await using var context = _fixture.CreateDbContext();

        var definitions = await context.Database
            .SqlQuery<string>(
                $"SELECT indexdef AS \"Value\" FROM pg_indexes WHERE indexname = 'ix_bids_auction_id_status'")
            .ToListAsync();

        Assert.Contains("(auction_id, status)", Assert.Single(definitions));
    }

    private async Task<Guid> AddActiveAuctionWithBidsAsync(int bidCount)
    {
        await using var context = _fixture.CreateDbContext();
        var startTime = DateTime.UtcNow.AddHours(-1);
        var auction = Auction.Create(
            "Auction With Bids",
            "Listing read model",
            new Money(100m, "USD"),
            startTime,
            AuctionDuration.FromDays(1),
            Guid.NewGuid()
        ).Value;

        for (var i = 1; i <= bidCount; i++)
        {
            var bid = auction.PlaceBid(Guid.NewGuid(), new Money(100m + (10m * i), "USD"), startTime.AddMinutes(i));
            Assert.True(bid.IsSuccess);
        }

        await new AuctionRepository(context).AddAsync(auction);
        await context.SaveChangesAsync();
        return auction.Id;
    }

    // Auction.Create makes a past-start auction Active, so seed it Pending with a future window and then move the
    // window into the past directly, which is the state a never-activated auction ends up in.
    private async Task<Guid> AddPendingAuctionAsync(DateTime startTime, DateTime endTime)
    {
        await using var context = _fixture.CreateDbContext();
        var auction = CreateSampleAuction();
        await new AuctionRepository(context).AddAsync(auction);
        await context.SaveChangesAsync();

        await context.Auctions
            .Where(a => a.Id == auction.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.StartTime, startTime)
                .SetProperty(a => a.EndTime, endTime));

        return auction.Id;
    }

    [Fact]
    public async Task AuctionRepository_Update_WithStaleVersion_ShouldThrowConcurrencyException()
    {
        // Arrange: persist an active auction (Close() increments Version, which is the concurrency token)
        await using var setupContext = _fixture.CreateDbContext();
        var setupRepository = new AuctionRepository(setupContext);
        var auction = Auction.Create(
            "Stale Version Test Auction",
            "Tests optimistic concurrency via Version token",
            new Money(500m, "USD"),
            DateTime.UtcNow.AddHours(-2),
            AuctionDuration.FromDays(1),
            Guid.NewGuid()
        ).Value;
        auction.Activate(DateTime.UtcNow.AddHours(-2));
        await setupRepository.AddAsync(auction);
        await setupContext.SaveChangesAsync();

        // Load and update from context A
        await using var contextA = _fixture.CreateDbContext();
        var repoA = new AuctionRepository(contextA);
        var auctionA = await repoA.GetByIdAsync(auction.Id);
        Assert.NotNull(auctionA);
        auctionA.Close(DateTime.UtcNow); // increments Version

        // Load and update from context B (simulates concurrent transaction)
        await using var contextB = _fixture.CreateDbContext();
        var repoB = new AuctionRepository(contextB);
        var auctionB = await repoB.GetByIdAsync(auction.Id);
        Assert.NotNull(auctionB);
        auctionB.Close(DateTime.UtcNow); // increments Version

        // Commit B first — B's version goes from 0→1 in DB
        await repoB.UpdateAsync(auctionB);
        await contextB.SaveChangesAsync();

        // Commit A — A still has original Version=0, but DB now has Version=1 → concurrency conflict
        await repoA.UpdateAsync(auctionA);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
            () => contextA.SaveChangesAsync()
        );
    }
}
