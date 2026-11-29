using AuctionKings.Application.DTOs;
using AuctionKings.Domain.Aggregates;

namespace AuctionKings.Application.Abstractions;

public interface IAuctionRepository
{
    Task<Auction?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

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
