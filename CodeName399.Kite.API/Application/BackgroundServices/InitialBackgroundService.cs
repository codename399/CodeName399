namespace CodeName399.Kite.API.Application.BackgroundServices
{
    using System.Collections.Concurrent;
    using System.Threading.Channels;
    using CodeName399.Kite.API.Application.Services;
    using CodeName399.Kite.API.Services;
    using CodeName399.Kite.API.Services.Interface;
    using CodeName399.Kite.API.Models;
    using CodeName399.Kite.API.Models.Indicator;
    using CodeName399.Kite.API.WebSocket.Interface;

    public class InitialBackgroundService : BackgroundService
    {
        private readonly ILogger<InitialBackgroundService> _logger;
        private readonly CommonService _commonService;
        private readonly TradingSettingsProvider _settings;
        private readonly MarketClock _marketClock;
        private readonly IMarketHoursService _marketHours;
        private readonly MarketQuotePublisher _quotePublisher;
        private readonly CandleBuilderApiClient _candleBuilder;
        private readonly IMarketDataWebSocketClient _webSocket;
        private readonly Channel<DateTime> _closedCandles = Channel.CreateUnbounded<DateTime>();
        private readonly ConcurrentDictionary<string, List<Candle>> _signalRHistory = new(StringComparer.OrdinalIgnoreCase);

        public InitialBackgroundService(
            ILogger<InitialBackgroundService> logger,
            CommonService commonService,
            TradingSettingsProvider settings,
            MarketClock marketClock,
            IMarketHoursService marketHours,
            MarketQuotePublisher quotePublisher,
            CandleBuilderApiClient candleBuilder,
            IMarketDataWebSocketClient webSocket)
        {
            _logger = logger;
            _commonService = commonService;
            _settings = settings;
            _marketClock = marketClock;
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
                await WaitForMarketOpenAsync(stoppingToken);
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        ownedStocks = await _commonService.GetOwnedStocksAsync();
                        var universe = await _candleBuilder.InitializeCandidatesAsync(
                            _settings.Current.MaxCandidates,
                            GetExcludedSymbols(ownedStocks),
                            stoppingToken);
                        if (universe.Count == 0)
                        {
                            _logger.LogWarning(
                                "Candle Builder returned no market-open candidates; selection will be retried. RetrySeconds={RetrySeconds}",
                                10);
                            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
                            continue;
                        }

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
                            candidates = MergeSignalRHistory(candidates, candleCloseTime);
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

        private async Task WaitForMarketOpenAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var now = _marketClock.Now;
                if (_marketClock.IsTradingDay
                    && now.TimeOfDay >= _settings.Current.MarketOpenTime
                    && now.TimeOfDay <= _settings.Current.MarketCloseTime)
                    return;

                var untilOpen = now.TimeOfDay < _settings.Current.MarketOpenTime
                    ? _settings.Current.MarketOpenTime - now.TimeOfDay
                    : TimeSpan.FromMinutes(1);
                var delay = TimeSpan.FromSeconds(Math.Clamp(untilOpen.TotalSeconds, 1, 60));
                await Task.Delay(delay, cancellationToken);
            }
        }

        private void OnCandleReceived(object? sender, CompletedMarketCandle completed)
        {
            if (completed?.Candle == null)
                return;

            if (!string.IsNullOrWhiteSpace(completed.SymbolToken) && completed.History is { Count: > 0 } history)
                _signalRHistory[completed.SymbolToken] = history;

            var closeTime = completed.Candle.Timestamp.AddMinutes(1);
            // The candle stream can be delayed while historical gaps are backfilled.
            // Keep every close event so the entry loop can drain it in order.
            _closedCandles.Writer.TryWrite(closeTime);
        }

        private List<MarketDataCandidateSnapshot> MergeSignalRHistory(
            IEnumerable<MarketDataCandidateSnapshot> candidates,
            DateTime candleCloseTime)
        {
            var result = new List<MarketDataCandidateSnapshot>();
            foreach (var candidate in candidates)
            {
                if (!_signalRHistory.TryGetValue(candidate.Tick.SymbolToken, out var signalRCandles))
                {
                    result.Add(candidate);
                    continue;
                }

                var merged = (candidate.Candles ?? [])
                    .Concat(signalRCandles)
                    .Where(candle => candle != null && candle.Timestamp.AddMinutes(1) <= candleCloseTime)
                    .GroupBy(candle => candle.Timestamp)
                    .Select(group => group.Last())
                    .OrderBy(candle => candle.Timestamp)
                    .TakeLast(500)
                    .ToList();
                result.Add(candidate with { Candles = merged });
            }

            return result;
        }
    }
}
