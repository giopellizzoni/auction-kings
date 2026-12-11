using AuctionKings.Shared.Common;
using MediatR;

namespace AuctionKings.Application.Auctions.Commands.CloseAuction;

/// <param name="AuctionId">The auction to close.</param>
/// <param name="Force">
/// <c>true</c> closes the auction even before its end time (administrative close);
/// <c>false</c> closes it only if it has already ended (automatic close).
/// </param>
public sealed record CloseAuctionCommand(Guid AuctionId, bool Force = false) : IRequest<Result>;
