using AuctionKings.Application.DTOs;
using AuctionKings.Domain.Aggregates;
using Mapster;

namespace AuctionKings.Application.Mappings;

internal sealed class AuctionMappingConfig : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<Bid, BidDto>()
            .ConstructUsing(src => new BidDto(
                src.Id,
                src.BidderId,
                src.Amount.Amount,
                src.Amount.Currency,
                src.PlacedAt,
                src.Status));
    }
}
