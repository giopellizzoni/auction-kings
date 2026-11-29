using AuctionKings.Application.Abstractions;
using AuctionKings.Application.Auctions.Queries.GetAuctionDetails;
using AuctionKings.Application.DTOs;
using AuctionKings.Domain.Enums;
using AuctionKings.UnitTests.Helpers;
using NSubstitute;

namespace AuctionKings.UnitTests.Application.Queries;

public sealed class GetAuctionDetailsQueryHandlerTests
{
    private static readonly DateTime Now = new(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly IAuctionRepository _auctionRepository = Substitute.For<IAuctionRepository>();
    private readonly InMemoryScopedCache _cacheService = new();
    private readonly GetAuctionDetailsQueryHandler _handler;

    public GetAuctionDetailsQueryHandlerTests()
    {
        _handler = new GetAuctionDetailsQueryHandler(_auctionRepository, _cacheService);
    }

    private static AuctionDetailDto CreateDetails(int bidCount = 0) =>
        new(
            Guid.NewGuid(),
            "Test Auction",
            "Description",
            150m,
            "USD",
            Now,
            Now.AddDays(1),
            AuctionStatus.Active,
            bidCount);

    [Fact]
    public async Task GetAuctionDetailsQueryHandler_ExistingAuction_ShouldReturnTheReadModelWithoutLoadingTheAggregate()
    {
        var details = CreateDetails(bidCount: 7);
        _auctionRepository.GetDetailsAsync(details.Id, Arg.Any<CancellationToken>()).Returns(details);

        var result = await _handler.Handle(new GetAuctionDetailsQuery(details.Id), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(details, result.Value);
        await _auctionRepository
            .DidNotReceive()
            .GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetAuctionDetailsQueryHandler_NonExistent_ShouldReturnFailure()
    {
        _auctionRepository
            .GetDetailsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns((AuctionDetailDto?)null);

        var query = new GetAuctionDetailsQuery(Guid.NewGuid());
        var result = await _handler.Handle(query, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("Auction.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task GetAuctionDetailsQueryHandler_CachedResult_ShouldNotHitRepository()
    {
        var cachedDto = CreateDetails();
        _cacheService.Seed(CacheScopes.Auction(cachedDto.Id), $"auction:{cachedDto.Id}", cachedDto);

        var query = new GetAuctionDetailsQuery(cachedDto.Id);
        var result = await _handler.Handle(query, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(cachedDto, result.Value);
        await _auctionRepository
            .DidNotReceive()
            .GetDetailsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetAuctionDetailsQueryHandler_NonExistent_ShouldNotBeCached()
    {
        var id = Guid.NewGuid();
        _auctionRepository.GetDetailsAsync(id, Arg.Any<CancellationToken>()).Returns((AuctionDetailDto?)null);

        await _handler.Handle(new GetAuctionDetailsQuery(id), CancellationToken.None);
        await _handler.Handle(new GetAuctionDetailsQuery(id), CancellationToken.None);

        // A missing auction is looked up every time, so it is never remembered after it is created.
        Assert.Equal(2, _cacheService.FactoryCalls);
        Assert.False(_cacheService.Contains(CacheScopes.Auction(id), $"auction:{id}"));
    }

    [Fact]
    public async Task GetAuctionDetailsQueryHandler_ShouldCacheInTheAuctionScope_AndReloadAfterInvalidation()
    {
        var details = CreateDetails();
        _auctionRepository.GetDetailsAsync(details.Id, Arg.Any<CancellationToken>()).Returns(details);
        var query = new GetAuctionDetailsQuery(details.Id);

        await _handler.Handle(query, CancellationToken.None);
        await _handler.Handle(query, CancellationToken.None);
        Assert.Equal(1, _cacheService.FactoryCalls);
        Assert.True(_cacheService.Contains(CacheScopes.Auction(details.Id), $"auction:{details.Id}"));

        await _cacheService.InvalidateScopeAsync(CacheScopes.Auction(details.Id));
        await _handler.Handle(query, CancellationToken.None);

        Assert.Equal(2, _cacheService.FactoryCalls);
    }
}
