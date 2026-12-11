using System.Text.Json;
using AuctionKings.Application.Abstractions;
using AuctionKings.Application.Exceptions;
using AuctionKings.Domain.Errors;
using AuctionKings.Shared.Common;
using MediatR;

namespace AuctionKings.Application.Behaviors;

public sealed class IdempotencyBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly JsonSerializerOptions SerializerOptions = BuildOptions();

    private readonly IIdempotencyService _idempotencyService;

    public IdempotencyBehavior(IIdempotencyService idempotencyService)
    {
        _idempotencyService = idempotencyService;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken
    )
    {
        if (request is not IIdempotentCommand idempotentCommand)
        {
            return await next(cancellationToken);
        }

        var key = idempotentCommand.IdempotencyKey;

        // 1. Redis fast path — cheapest check first.
        var cached = await _idempotencyService.GetCachedResponseAsync(key, cancellationToken);
        if (cached is not null)
        {
            return JsonSerializer.Deserialize<TResponse>(cached, SerializerOptions)!;
        }

        // 2. Atomic DB reservation.
        var reservation = await _idempotencyService.TryReserveAsync(key, cancellationToken);

        switch (reservation.Outcome)
        {
            case IdempotencyReservationOutcome.Completed:
                return JsonSerializer.Deserialize<TResponse>(reservation.StoredResponse!, SerializerOptions)!;

            case IdempotencyReservationOutcome.InFlight:
                throw new DuplicateCommandException(key);
        }

        // 3. Execute the handler; release the reservation if it throws.
        TResponse response;
        try
        {
            response = await next(cancellationToken);
        }
        catch
        {
            await _idempotencyService.ReleaseAsync(key, CancellationToken.None);
            throw;
        }

        // A concurrency conflict is transient and changed nothing: storing it would replay the 409 for the whole
        // TTL to a client that retries with the same key, so free the key instead.
        if (response is Result { IsFailure: true } result && result.Error == DomainErrors.Auction.ConcurrencyConflict)
        {
            await _idempotencyService.ReleaseAsync(key, CancellationToken.None);
            return response;
        }

        // 4. Persist response so future duplicates get a replay.
        var responseJson = JsonSerializer.Serialize(response, SerializerOptions);
        await _idempotencyService.CompleteAsync(key, responseJson, CancellationToken.None);

        return response;
    }

    private static JsonSerializerOptions BuildOptions()
    {
        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        opts.Converters.Add(new ResultJsonConverterFactory());
        return opts;
    }
}
