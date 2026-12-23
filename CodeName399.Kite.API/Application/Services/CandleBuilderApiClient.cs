using CodeName399.Kite.API.Models.Indicator;

namespace CodeName399.Kite.API.Application.Services;

public sealed class CandleBuilderApiClient
{
    private readonly CandleBuilderMarketDataClient _marketData;

    public CandleBuilderApiClient(CandleBuilderMarketDataClient marketData)
    {
        _marketData = marketData;
    }

    public Task<List<Candle>> GetCompletedCandlesAsync(
        string symbolToken,
        DateTime candleCloseTime,
        CancellationToken cancellationToken = default) =>
        _marketData.GetCompletedCandlesAsync(symbolToken, candleCloseTime, cancellationToken);

    public Task<List<Candle>> GetAggregatedCandlesAsync(
        string symbolToken,
        DateTime candleCloseTime,
        TimeSpan interval,
        CancellationToken cancellationToken = default) =>
        _marketData.GetAggregatedCandlesAsync(symbolToken, candleCloseTime, interval, cancellationToken);
}
