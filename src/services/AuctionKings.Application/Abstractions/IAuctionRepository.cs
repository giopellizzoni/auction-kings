using AuctionKings.Application.DTOs;
using AuctionKings.Domain.Aggregates;

namespace AuctionKings.Application.Abstractions;

public interface IAuctionRepository
{
    /// <summary>
    /// Loads the aggregate for a command. <see cref="Auction.Bids"/> contains only the open bids
    /// (<c>Winning</c>/<c>Active</c>), so its count is not the number of bids of the auction. To read an auction,
    /// use <see cref="GetDetailsAsync"/>.
    /// </summary>
    Task<Auction?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Read model of one auction, or <c>null</c> if it does not exist. The bid count is computed by the database.
    /// </summary>
    Task<AuctionDetailDto?> GetDetailsAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Read model of one page of active auctions, soonest end time first. The bid count is computed by the
    /// database; no aggregate or bid is loaded.
    /// </summary>
    Task<IReadOnlyList<AuctionSummaryDto>> GetActiveAuctionSummariesAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken = default
    );

    Task<int> CountActiveAuctionsAsync(CancellationToken cancellationToken = default);

    Task AddAsync(Auction auction, CancellationToken cancellationToken = default);

    Task UpdateAsync(Auction auction, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Auction>> GetExpiredAuctionsAsync(
        DateTime now,
        int batchSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Pending auctions whose <c>StartTime &lt;= now</c>, oldest start first. This deliberately includes ones that
    /// already ended: activating them is rejected and ActivateAuctionCommandHandler cancels them, which removes
    /// them from the Pending set (so they cannot starve later auctions).
    /// </summary>
    Task<IReadOnlyList<Auction>> GetPendingAuctionsToActivateAsync(
        DateTime now,
        int batchSize,
        CancellationToken cancellationToken = default);
}
