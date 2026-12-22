using CodeName399.Kite.API.Application.Services;
using CodeName399.Kite.API.Services.Interface;
using CodeName399.Kite.API.Models.Indicator;

namespace CodeName399.Kite.API.Services;

public sealed class SquareOffService
{
    private readonly CommonService _commonService;
    private readonly TradingSettingsProvider _settings;
    private readonly MarketClock _marketClock;
    private readonly ILogger<SquareOffService> _logger;
    private readonly IAngelOneService _angel;
    private readonly IInstrumentService _instrumentService;

    public SquareOffService(
        CommonService commonService,
        TradingSettingsProvider settings,
        MarketClock marketClock,
        ILogger<SquareOffService> logger,
        IAngelOneService angel,
        IInstrumentService instrumentService)
    {
        _commonService = commonService;
        _settings = settings;
        _marketClock = marketClock;
        _logger = logger;
        _angel = angel;
        _instrumentService = instrumentService;
    }

    /// <summary>
    /// Sends every owned position through CommonService.PlaceSellOrder, bypassing
    /// the normal price-change threshold. No new model/configuration fields are needed.
    /// </summary>
    public async Task ExecuteAtMarketCloseAsync(CancellationToken token = default)
    {
        if (!_marketClock.IsTradingDay || !_settings.Current.AutoSquareOff)
            return;

        token.ThrowIfCancellationRequested();

        var ownedStocks = await _commonService.GetOwnedStocksAsync();
        if (ownedStocks.Count == 0)
        {
            _logger.LogInformation("Square-off skipped: no owned positions.");
            return;
        }

        var candles = new Dictionary<string, List<Candle>>(StringComparer.OrdinalIgnoreCase);
        foreach (var trade in ownedStocks.Values)
        {
            token.ThrowIfCancellationRequested();

            decimal exitPrice = trade.EntryPrice;
            try
            {
                var ltp = await _angel.GetLtpDataAsync(
                    trade.Exchange,
                    trade.Symbol,
                    trade.SymbolToken,
                    token);
                if (ltp.HasValue && ltp.Value > 0m)
                    exitPrice = ltp.Value;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Unable to fetch square-off LTP; using entry price for paper close. Symbol={Symbol}",
                    trade.Symbol);
            }

            var timestamp = _marketClock.Now;
            candles[trade.SymbolToken] =
            [
                new Candle
                {
                    Timestamp = timestamp,
                    Open = exitPrice,
                    High = exitPrice,
                    Low = exitPrice,
                    Close = exitPrice
                }
            ];
        }

        await _commonService.PlaceSellOrder(
            ownedStocks,
            candles,
            forceSquareOff: true);

        _logger.LogInformation(
            "Square-off sell pipeline completed for {PositionCount} owned positions.",
            ownedStocks.Count);
    }
}
