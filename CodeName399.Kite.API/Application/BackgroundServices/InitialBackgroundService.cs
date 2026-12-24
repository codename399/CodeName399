namespace CodeName399.Kite.API.Application.BackgroundServices
{
    using System.Threading.Channels;
    using CodeName399.Kite.API.Application.Services;
    using CodeName399.Kite.API.Services;
    using CodeName399.Kite.API.Services.Interface;
    using CodeName399.Kite.API.Models;
    using CodeName399.Kite.API.WebSocket.Interface;

    public class InitialBackgroundService : BackgroundService
    {
        private readonly ILogger<InitialBackgroundService> _logger;
        private readonly CommonService _commonService;
        private readonly TradingSettingsProvider _settings;
        private readonly IMarketHoursService _marketHours;
        private readonly MarketQuotePublisher _quotePublisher;
        private readonly CandleBuilderApiClient _candleBuilder;
        private readonly IMarketDataWebSocketClient _webSocket;
        private readonly Channel<DateTime> _closedCandles = Channel.CreateUnbounded<DateTime>();

        public InitialBackgroundService(
            ILogger<InitialBackgroundService> logger,
            CommonService commonService,
            TradingSettingsProvider settings,
            IMarketHoursService marketHours,
            MarketQuotePublisher quotePublisher,
            CandleBuilderApiClient candleBuilder,
            IMarketDataWebSocketClient webSocket)
        {
            _logger = logger;
            _commonService = commonService;
            _settings = settings;
            _marketHours = marketHours;
            _quotePublisher = quotePublisher;
            _candleBuilder = candleBuilder;
            _webSocket = webSocket;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("InitialBackgroundService started at {Time} IST", _commonService.GetIndianTime());
            _webSocket.CandleReceived += OnCandleReceived;
            try
            {
                var ownedStocks = new Dictionary<string, TradeOrder>(StringComparer.OrdinalIgnoreCase);
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        ownedStocks = await _commonService.GetOwnedStocksAsync();
                        var universe = await _candleBuilder.InitializeCandidatesAsync(
                            _settings.Current.MaxCandidates,
                            GetExcludedSymbols(ownedStocks),
                            stoppingToken);
                        _logger.LogInformation("Candle Builder initialized the entry universe. Candidates={CandidateCount}", universe.Count);
                        break;
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Candle Builder entry-candidate initialization failed; retrying.");
                        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
                    }
                }

                var processedCloses = new HashSet<DateTime>();
                while (await _closedCandles.Reader.WaitToReadAsync(stoppingToken))
                {
                    while (_closedCandles.Reader.TryRead(out var candleCloseTime))
                    {
                        if (!processedCloses.Add(candleCloseTime))
                            continue;

                        try
                        {
                            if (!_marketHours.IsOpen() || !_marketHours.IsNewEntryOpen())
                                continue;

                            ownedStocks = await _commonService.GetOwnedStocksAsync();
                            var candidates = await _candleBuilder.GetTopCandidatesAsync(
                                _settings.Current.MaxCandidates,
                                GetExcludedSymbols(ownedStocks),
                                candleCloseTime,
                                stoppingToken);
                            var (quotes, candles) = _commonService.PrepareEntryCandidates(candidates);
                            await _quotePublisher.PublishSnapshotAsync(quotes);
                            _commonService.ConfigureEntryWatchlist(quotes, candles);
                            await _commonService.PlaceBuyOrders(quotes.ToHashSet(), candles);
                            _logger.LogInformation(
                                "ENTRY CYCLE READY CandleClose={CandleCloseTime} Candidates={CandidateCount}; QuoteAndCandleSource=CandleBuilder",
                                candleCloseTime,
                                quotes.Count);
                        }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Error during buy processing for Candle Builder close {CandleCloseTime}.", candleCloseTime);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Candle Builder entry-candidate initialization failed.");
            }
            finally
            {
                _webSocket.CandleReceived -= OnCandleReceived;
            }

            _logger.LogInformation("InitialBackgroundService stopped at {Time} IST", _commonService.GetIndianTime());
        }

        private List<string> GetExcludedSymbols(IReadOnlyDictionary<string, TradeOrder> ownedStocks) =>
            (_settings.Current.ExcludedSymbols ?? [])
                .Concat(ownedStocks.Values.Select(trade => trade.Symbol))
                .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        private void OnCandleReceived(object? sender, CompletedMarketCandle completed)
        {
            if (completed?.Candle == null)
                return;

            var closeTime = completed.Candle.Timestamp.AddMinutes(1);
            var now = _commonService.GetIndianTime();
            if (closeTime.Date == now.Date
                && closeTime >= now.AddMinutes(-2)
                && closeTime <= now.AddSeconds(5))
                _closedCandles.Writer.TryWrite(closeTime);
        }
    }
}
