using System.Net.Http.Json;
using System.Text.Json;
using AuctionKings.Application.Abstractions;
using AuctionKings.Domain.Aggregates;
using AuctionKings.Domain.ValueObjects;
using AuctionKings.Infrastructure.Persistence;
using AuctionKings.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace AuctionKings.IntegrationTests.Api;

/// <summary>The public read endpoints, through the real host and database.</summary>
[Collection("AuthApi")]
public sealed class AuctionReadEndpointTests(AuthApiFactory factory)
{
    [Fact]
    public async Task GetAuctions_reports_the_number_of_bids_of_each_auction()
    {
        var auctionId = await SeedAuctionEndingSoonAsync(bidCount: 3);
        var client = factory.CreateClient();

        var page = await client.GetFromJsonAsync<JsonElement>("api/v1/auctions?page=1&pageSize=50");

        var item = Assert.Single(
            page.GetProperty("items").EnumerateArray(),
            a => a.GetProperty("id").GetGuid() == auctionId);
        Assert.Equal(3, item.GetProperty("bidCount").GetInt32());
    }

    [Fact]
    public async Task GetAuctionById_reports_the_number_of_bids()
    {
        var auctionId = await SeedAuctionEndingSoonAsync(bidCount: 2);
        var client = factory.CreateClient();

        var details = await client.GetFromJsonAsync<JsonElement>($"api/v1/auctions/{auctionId}");

        Assert.Equal(2, details.GetProperty("bidCount").GetInt32());
        Assert.Equal(120m, details.GetProperty("currentPrice").GetDecimal());
    }

    // Ends within minutes so it sorts onto the first page whatever the other tests of the collection created.
    private async Task<Guid> SeedAuctionEndingSoonAsync(int bidCount)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
        var startTime = DateTime.UtcNow.AddDays(-1).AddMinutes(2);
        var auction = Auction.Create(
            "Listing Test Auction",
            "Read endpoint",
            new Money(100m, "USD"),
            startTime,
            AuctionDuration.FromDays(1),
            Guid.NewGuid()
        ).Value;

        for (var i = 1; i <= bidCount; i++)
        {
            // Placed early in the window, so anti-sniping does not move the end time.
            var bid = auction.PlaceBid(Guid.NewGuid(), new Money(100m + (10m * i), "USD"), startTime.AddMinutes(i));
            Assert.True(bid.IsSuccess);
        }

        context.Auctions.Add(auction);
        await context.SaveChangesAsync();

        await scope.ServiceProvider
            .GetRequiredService<ICacheInvalidationService>()
            .InvalidateActiveListingsAsync();

        return auction.Id;
    }
}
