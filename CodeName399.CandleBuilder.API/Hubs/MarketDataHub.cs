using CodeName399.CandleBuilder.API.Domain;
using CodeName399.CandleBuilder.API.Services;
using Microsoft.AspNetCore.SignalR;

namespace CodeName399.CandleBuilder.API.Hubs;

public sealed class MarketDataHub : Hub
{
    private readonly AngelMarketDataWebSocketClient _marketData;
    private readonly MarketCandleBuilder _candleBuilder;

    public MarketDataHub(AngelMarketDataWebSocketClient marketData, MarketCandleBuilder candleBuilder)
    {
        _marketData = marketData;
        _candleBuilder = candleBuilder;
    }

    public Task Subscribe(IReadOnlyCollection<string> tokens, string exchange) =>
        _marketData.SubscribeAsync(tokens, exchange);

    public Task Unsubscribe(IReadOnlyCollection<string> tokens, string exchange) =>
        _marketData.UnsubscribeAsync(tokens, exchange);

    public Task SetSubscriptions(IReadOnlyCollection<MarketSubscription> subscriptions) =>
        _marketData.SetSubscriptionsAsync(subscriptions);

    public Task<List<Candle>> GetCompletedCandles(string symbolToken, DateTime candleCloseTime) =>
        _candleBuilder.GetCompletedCandlesAsync(symbolToken, candleCloseTime, Context.ConnectionAborted);

    public Task<List<Candle>> GetAggregatedCandles(string symbolToken, DateTime candleCloseTime, int intervalMinutes)
    {
        if (intervalMinutes is < 1 or > 1440)
            throw new HubException("intervalMinutes must be between 1 and 1440.");

        return _candleBuilder.GetAggregatedCandlesAsync(
            symbolToken,
            candleCloseTime,
            TimeSpan.FromMinutes(intervalMinutes),
            Context.ConnectionAborted);
    }
}
