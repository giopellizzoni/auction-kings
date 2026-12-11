using AuctionKings.Domain.Enums;
using AuctionKings.Domain.Errors;
using AuctionKings.Domain.Events;
using AuctionKings.Domain.ValueObjects;
using AuctionKings.Shared.Common;

namespace AuctionKings.Domain.Aggregates;

public sealed class Auction : AggregateRoot
{
    private static readonly TimeSpan AntiSnipingThreshold = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AntiSnipingExtension = TimeSpan.FromMinutes(5);

    private readonly List<Bid> _bids = [];

    public string Title { get; private set; }
    public string Description { get; private set; }
    public Money StartingPrice { get; private set; }
    public Money CurrentPrice { get; private set; }
    public DateTime StartTime { get; private set; }
    public DateTime EndTime { get; private set; }
    public AuctionStatus Status { get; private set; }
    public Guid SellerId { get; private set; }
    public Guid? WinnerId { get; private set; }
    public int Version { get; private set; }

    /// <summary>
    /// The bids held by this instance. An auction loaded to run a command holds only the open ones
    /// (<see cref="BidStatus.Winning"/>/<see cref="BidStatus.Active"/>) plus those placed on it since, which is all
    /// the rules here need: never use <c>Bids.Count</c> as the auction's number of bids, and do not write a rule that
    /// depends on closed bids without changing what the repository loads.
    /// </summary>
    public IReadOnlyList<Bid> Bids => _bids.AsReadOnly();

    private Auction() : base(Guid.NewGuid()) { }

    public static Result<Auction> Create(
        string title,
        string description,
        Money startingPrice,
        DateTime startTime,
        AuctionDuration duration,
        Guid sellerId)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return Result.Failure<Auction>(DomainErrors.Auction.TitleRequired);
        }

        if (sellerId == Guid.Empty)
        {
            return Result.Failure<Auction>(DomainErrors.Auction.SellerRequired);
        }

        var endTime = duration.GetEndTime(startTime);

        // Auctions whose StartTime is in the past (or now) become Active immediately;
        // future-dated auctions start as Pending and are activated by AuctionActivationWorker.
        var status = startTime <= DateTime.UtcNow ? AuctionStatus.Active : AuctionStatus.Pending;

        var auction = new Auction
        {
            Title = title,
            Description = description ?? string.Empty,
            StartingPrice = startingPrice,
            CurrentPrice = startingPrice,
            StartTime = startTime,
            EndTime = endTime,
            Status = status,
            SellerId = sellerId,
            Version = 0,
        };

        auction.AddDomainEvent(new AuctionCreatedEvent(
            auction.Id,
            title,
            sellerId,
            startingPrice,
            startTime,
            endTime));

        return Result.Success(auction);
    }

    public Result Activate(DateTime now)
    {
        // Already Active stays an idempotent Success even when EndTime has passed: activation already happened,
        // and closing an overdue auction is AuctionCloseWorker's job, not Activate's.
        if (Status == AuctionStatus.Active)
        {
            return Result.Success();
        }

        if (Status != AuctionStatus.Pending)
        {
            return Result.Failure(DomainErrors.Auction.NotActive);
        }

        if (now < StartTime)
        {
            return Result.Success();
        }

        // A Pending auction whose window has already closed must never become Active (same boundary as PlaceBid).
        if (now >= EndTime)
        {
            return Result.Failure(DomainErrors.Auction.Ended);
        }

        Status = AuctionStatus.Active;
        Version++;

        AddDomainEvent(new AuctionActivatedEvent(Id, now));

        return Result.Success();
    }

    public Result<Bid> PlaceBid(Guid bidderId, Money amount, DateTime now)
    {
        if (Status != AuctionStatus.Active)
        {
            return Result.Failure<Bid>(DomainErrors.Auction.NotActive);
        }

        if (now >= EndTime)
        {
            return Result.Failure<Bid>(DomainErrors.Auction.Ended);
        }

        if (bidderId == SellerId)
        {
            return Result.Failure<Bid>(DomainErrors.Auction.CannotBidOnOwnAuction);
        }

        if (!string.Equals(amount.Currency, CurrentPrice.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<Bid>(DomainErrors.Bid.CurrencyMismatch);
        }

        var currentWinningBid = _bids.FirstOrDefault(b => b.Status == BidStatus.Winning);

        if (currentWinningBid?.BidderId == bidderId)
        {
            return Result.Failure<Bid>(DomainErrors.Auction.CannotOutbidSelf);
        }

        var minimumBid = BidIncrement.GetMinimumBid(CurrentPrice);
        if (amount < minimumBid)
        {
            return Result.Failure<Bid>(DomainErrors.Auction.BidTooLow);
        }

        currentWinningBid?.MarkAsOutbid();

        var bid = Bid.Create(Id, bidderId, amount, now);
        bid.MarkAsWinning();
        _bids.Add(bid);

        CurrentPrice = amount;
        Version++;

        AddDomainEvent(new BidPlacedEvent(Id, bid.Id, bidderId, amount, now));

        var timeRemaining = EndTime - now;
        if (timeRemaining < AntiSnipingThreshold)
        {
            EndTime = EndTime.Add(AntiSnipingExtension);
            AddDomainEvent(new AuctionExtendedEvent(Id, EndTime, AntiSnipingExtension));
        }

        return Result.Success(bid);
    }

    /// <summary>
    /// Automatic close: only an Active auction whose <see cref="EndTime"/> has been reached. A bid placed near the
    /// end extends <see cref="EndTime"/> (anti-sniping), so a caller that saw the auction as expired may be too early.
    /// </summary>
    public Result CloseExpired(DateTime now)
    {
        if (Status != AuctionStatus.Active)
        {
            return Result.Failure(DomainErrors.Auction.NotActive);
        }

        if (now < EndTime)
        {
            return Result.Failure(DomainErrors.Auction.NotYetEnded);
        }

        return Close(now);
    }

    /// <summary>Closes the auction regardless of <see cref="EndTime"/> (administrative close).</summary>
    public Result Close(DateTime now)
    {
        if (Status == AuctionStatus.Closed)
        {
            return Result.Failure(DomainErrors.Auction.AlreadyClosed);
        }

        if (Status == AuctionStatus.Cancelled)
        {
            return Result.Failure(DomainErrors.Auction.AlreadyCancelled);
        }

        Status = AuctionStatus.Closed;
        Version++;

        var winningBid = _bids.FirstOrDefault(b => b.Status == BidStatus.Winning);

        if (winningBid is not null)
        {
            winningBid.MarkAsWon();
            WinnerId = winningBid.BidderId;

            AddDomainEvent(new AuctionClosedEvent(Id, now, WinnerId));
            AddDomainEvent(new WinnerDeterminedEvent(Id, winningBid.BidderId, winningBid.Amount));
        }
        else
        {
            AddDomainEvent(new AuctionClosedEvent(Id, now, null));
        }

        return Result.Success();
    }

    public Result Cancel(DateTime now)
    {
        if (Status == AuctionStatus.Closed)
        {
            return Result.Failure(DomainErrors.Auction.AlreadyClosed);
        }

        if (Status == AuctionStatus.Cancelled)
        {
            return Result.Failure(DomainErrors.Auction.AlreadyCancelled);
        }

        Status = AuctionStatus.Cancelled;
        Version++;

        foreach (var bid in _bids.Where(b => b.Status is BidStatus.Active or BidStatus.Winning))
        {
            bid.Cancel();
        }

        AddDomainEvent(new AuctionCancelledEvent(Id, now));

        return Result.Success();
    }
}
