using CodeName399.Kite.API.Application.Services;
using CodeName399.Kite.API.Services;
using CodeName399.Kite.API.WebSocket.Interface;

namespace CodeName399.Kite.API.BackgroundServices;

public sealed class CandleBuilderWebSocketBackgroundService : BackgroundService
{
    private readonly IMarketDataWebSocketClient _marketData;
    private readonly CommonService _commonService;
    private readonly MarketQuotePublisher _quotePublisher;
    private readonly ILogger<CandleBuilderWebSocketBackgroundService> _logger;

    public CandleBuilderWebSocketBackgroundService(
        IMarketDataWebSocketClient marketData,
        CommonService commonService,
        MarketQuotePublisher quotePublisher,
        ILogger<CandleBuilderWebSocketBackgroundService> logger)
    {
        _marketData = marketData;
        _commonService = commonService;
        _quotePublisher = quotePublisher;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wasConnected = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var isConnected = _marketData.IsConnected;
                if (isConnected && !wasConnected)
                {
                    var ownedStocks = await _commonService.GetOwnedStocksAsync();
                    if (ownedStocks.Count > 0)
                    {
                        await _quotePublisher.SeedOwnedAsync(ownedStocks.Values);
                        foreach (var trade in ownedStocks.Values.Where(trade => !string.IsNullOrWhiteSpace(trade.SymbolToken)))
                            await _marketData.SubscribeAsync([trade.SymbolToken], trade.Exchange);
                    }
                }

                wasConnected = isConnected;
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                wasConnected = false;
                _logger.LogError(ex, "Failed to initialize Kite subscriptions with Candle Builder.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
