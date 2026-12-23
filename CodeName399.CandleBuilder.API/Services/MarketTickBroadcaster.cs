using CodeName399.CandleBuilder.API.Domain;
using CodeName399.CandleBuilder.API.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class MarketTickBroadcaster
{
    private readonly IHubContext<MarketDataHub> _hub;

    public MarketTickBroadcaster(IHubContext<MarketDataHub> hub)
    {
        _hub = hub;
    }

    public Task PublishTickAsync(MarketTick tick, CancellationToken cancellationToken = default) =>
        _hub.Clients.All.SendAsync("TickReceived", tick, cancellationToken);

    public Task PublishCandleAsync(CompletedMarketCandle candle, CancellationToken cancellationToken = default) =>
        _hub.Clients.All.SendAsync("CandleClosed", candle, cancellationToken);
}
