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
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var completedCandles = await _candleBuilder.GetNewlyCompletedCandlesAsync(
                    DateTime.UtcNow,
                    stoppingToken);
                foreach (var completed in completedCandles)
                    await _broadcaster.PublishCandleAsync(completed, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to publish completed market candles.");
            }
        }
    }
}
