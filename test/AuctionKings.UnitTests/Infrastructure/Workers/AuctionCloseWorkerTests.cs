using AuctionKings.Application.Abstractions;
using AuctionKings.Application.Auctions.Commands.CloseAuction;
using AuctionKings.BackgroundWorkers.Workers;
using AuctionKings.Domain.Aggregates;
using AuctionKings.Domain.Errors;
using AuctionKings.Domain.ValueObjects;
using AuctionKings.Shared.Common;
using AuctionKings.UnitTests.Helpers;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace AuctionKings.UnitTests.Infrastructure.Workers;

public sealed class AuctionCloseWorkerTests : IDisposable
{
    private readonly IAuctionRepository _repository = Substitute.For<IAuctionRepository>();
    private readonly ISender _sender = Substitute.For<ISender>();
    private readonly AuctionCloseWorkerOptions _options = new() { PollingIntervalSeconds = 10, BatchSize = 50 };
    private readonly FakeDateTimeProvider _clock = new(new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc));
    private readonly IServiceScopeFactory _scopeFactory = Substitute.For<IServiceScopeFactory>();
    private readonly AuctionCloseWorker _worker;

    public AuctionCloseWorkerTests()
    {
        var scope = Substitute.For<IServiceScope>();
        var serviceProvider = Substitute.For<IServiceProvider>();

        serviceProvider.GetService(typeof(IAuctionRepository)).Returns(_repository);
        serviceProvider.GetService(typeof(ISender)).Returns(_sender);

        scope.ServiceProvider.Returns(serviceProvider);
        var asyncScope = new AsyncServiceScope(scope);
        _scopeFactory.CreateAsyncScope().Returns(asyncScope);

        _worker = new AuctionCloseWorker(
            _scopeFactory,
            Options.Create(_options),
            _clock,
            NullLogger<AuctionCloseWorker>.Instance
        );
    }

    public void Dispose() => _worker.Dispose();

    private Auction BuildAuction() => Auction.Create(
        "Test Auction",
        "Description",
        new Money(100m, "USD"),
        _clock.UtcNow.AddDays(-2),
        new AuctionDuration(TimeSpan.FromHours(1)),
        Guid.NewGuid()
    ).Value;

    [Fact]
    public async Task CloseExpiredAuctionsAsync_WithExpiredAuctions_SendsCloseCommand()
    {
        var auction = BuildAuction();
        _repository
            .GetExpiredAuctionsAsync(Arg.Any<DateTime>(), _options.BatchSize, Arg.Any<CancellationToken>())
            .Returns([auction]);
        _sender
            .Send(Arg.Any<CloseAuctionCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        await _worker.CloseExpiredAuctionsAsync(CancellationToken.None);

        await _sender.Received(1).Send(
            Arg.Is<CloseAuctionCommand>(c => c.AuctionId == auction.Id && !c.Force),
            Arg.Any<CancellationToken>()
        );
    }

    [Fact]
    public async Task CloseExpiredAuctionsAsync_AuctionExtendedMeanwhile_DoesNotLogAWarning()
    {
        var auction = BuildAuction();
        _repository
            .GetExpiredAuctionsAsync(Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([auction]);
        _sender
            .Send(Arg.Any<CloseAuctionCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(DomainErrors.Auction.NotYetEnded));
        var logger = new TestLogger<AuctionCloseWorker>();
        using var worker = new AuctionCloseWorker(_scopeFactory, Options.Create(_options), _clock, logger);

        await worker.CloseExpiredAuctionsAsync(CancellationToken.None);

        Assert.DoesNotContain(logger.Logs, l => l.Level >= LogLevel.Warning);
        Assert.True(logger.HasLog(LogLevel.Information, auction.Id.ToString()));
    }

    [Fact]
    public async Task CloseExpiredAuctionsAsync_NoExpiredAuctions_SendsNoCommands()
    {
        _repository
            .GetExpiredAuctionsAsync(Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([]);

        await _worker.CloseExpiredAuctionsAsync(CancellationToken.None);

        await _sender.DidNotReceive().Send(Arg.Any<CloseAuctionCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CloseExpiredAuctionsAsync_OneAuctionFails_ContinuesWithOthers()
    {
        var a1 = BuildAuction();
        var a2 = BuildAuction();
        _repository
            .GetExpiredAuctionsAsync(Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([a1, a2]);
        _sender
            .Send(Arg.Is<CloseAuctionCommand>(c => c.AuctionId == a1.Id), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("transient error"));
        _sender
            .Send(Arg.Is<CloseAuctionCommand>(c => c.AuctionId == a2.Id), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        await _worker.CloseExpiredAuctionsAsync(CancellationToken.None);

        await _sender.Received(1).Send(
            Arg.Is<CloseAuctionCommand>(c => c.AuctionId == a2.Id),
            Arg.Any<CancellationToken>()
        );
    }

    [Fact]
    public async Task CloseExpiredAuctionsAsync_QueriesRepositoryWithInjectedClockTime()
    {
        _repository
            .GetExpiredAuctionsAsync(Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([]);

        await _worker.CloseExpiredAuctionsAsync(CancellationToken.None);

        await _repository.Received(1).GetExpiredAuctionsAsync(
            _clock.UtcNow,
            _options.BatchSize,
            Arg.Any<CancellationToken>()
        );
    }
}
