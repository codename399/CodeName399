using CodeName399.CandleBuilder.API.Domain;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class MarketCandlePublisher : BackgroundService
{
    private readonly MarketCandleBuilder _candleBuilder;
    private readonly MarketTickBroadcaster _broadcaster;
    private readonly ILogger<MarketCandlePublisher> _logger;

    public MarketCandlePublisher(
        MarketCandleBuilder candleBuilder,
        MarketTickBroadcaster broadcaster,
        ILogger<MarketCandlePublisher> logger)
    {
        _candleBuilder = candleBuilder;
        _broadcaster = broadcaster;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        var pending = new Queue<CompletedMarketCandle>();
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var completedCandles = await _candleBuilder.GetNewlyCompletedCandlesAsync(
                    DateTime.UtcNow,
                    stoppingToken);
                foreach (var group in completedCandles.GroupBy(candle => candle.SymbolToken, StringComparer.OrdinalIgnoreCase))
                {
                    var latest = group.OrderBy(candle => candle.Candle.Timestamp).Last();
                    var history = await _candleBuilder.GetCompletedCandlesAsync(
                        latest.SymbolToken,
                        latest.Candle.Timestamp.AddMinutes(1),
                        stoppingToken);
                    pending.Enqueue(new CompletedMarketCandle(latest.SymbolToken, latest.Candle, history));
                }

                while (pending.TryPeek(out var completed))
                {
                    await _broadcaster.PublishCandleAsync(completed, stoppingToken);
                    pending.Dequeue();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to publish completed market candles; pending candles will be retried.");
            }
        }
    }
}
