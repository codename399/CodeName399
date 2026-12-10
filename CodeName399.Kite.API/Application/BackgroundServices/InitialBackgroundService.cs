namespace CodeName399.Kite.API.Application.BackgroundServices
{
    using CodeName399.Kite.API.Application.Services;
    using CodeName399.Kite.API.Services;
    using CodeName399.Kite.API.Services.Interface;
    using CodeName399.Kite.API.Models.Indicator;

    public class InitialBackgroundService : BackgroundService
    {
        private readonly ILogger<InitialBackgroundService> _logger;
        private readonly CommonService _commonService;
        private readonly IInstrumentService _instrumentService;
        private readonly IAngelOneService _angel;
        private readonly TradingSettingsProvider _settings;
        private readonly IMarketHoursService _marketHours;
        private readonly MarketQuotePublisher _quotePublisher;

        public InitialBackgroundService(
            ILogger<InitialBackgroundService> logger,
            CommonService commonService,
            IInstrumentService instrumentService,
            IAngelOneService angel,
            TradingSettingsProvider settings,
            IMarketHoursService marketHours,
            MarketQuotePublisher quotePublisher)
        {
            _logger = logger;
            _commonService = commonService;
            _instrumentService = instrumentService;
            _angel = angel;
            _settings = settings;
            _marketHours = marketHours;
            _quotePublisher = quotePublisher;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("InitialBackgroundService started at {Time} IST", _commonService.GetIndianTime());

            // Keep the candle schedule anchored to exchange minute boundaries.
            // Recomputing a one-minute delay after a long-running cycle caused
            // alternating candle closes to be skipped (the cycle itself takes
            // longer than one minute when quote batches are large).
            var nextCandleClose = _commonService.GetNextCandleCloseTime();
            List<Instrument>? candidateInstruments = null;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var delay = _commonService.GetDelayUntilCandleClose(nextCandleClose);
                    if (delay > TimeSpan.Zero)
                        await Task.Delay(delay, stoppingToken);
                    if (stoppingToken.IsCancellationRequested)
                        break;

                    var actualNow = _commonService.GetIndianTime();
                    var lag = actualNow - nextCandleClose;
                    if (lag > TimeSpan.FromSeconds(45))
                    {
                        // Do not replay stale entry checks with current LTP. Jump
                        // to the latest fully closed minute and report the missed
                        // closes explicitly. The quote scan is also parallelized
                        // so normal cycles should remain close to one minute.
                        var latestClosed = new DateTime(actualNow.Year, actualNow.Month, actualNow.Day,
                            actualNow.Hour, actualNow.Minute, 0, DateTimeKind.Unspecified);
                        if (latestClosed > nextCandleClose)
                        {
                            var skipped = (int)(latestClosed - nextCandleClose).TotalMinutes;
                            _logger.LogWarning("BUY CANDLE SCHEDULER LAG. Skipping {SkippedCandles} stale close(s). Scheduled={Scheduled} LatestClosed={LatestClosed} LagSeconds={LagSeconds:F1}",
                                skipped, nextCandleClose, latestClosed, lag.TotalSeconds);
                            nextCandleClose = latestClosed;
                        }
                    }

                    var candleCloseTime = nextCandleClose;
                    nextCandleClose = nextCandleClose.AddMinutes(1);
                    //if (!_marketHours.IsOpen())
                    //{
                    //    _commonService.ClearEntryWatchlist("MarketClosed");
                    //    _logger.LogDebug("Skipping buy cycle: market is closed. Time={Time} IST", candleCloseTime);
                    //    continue;
                    //}

                    //// IsOpen controls the exchange session; IsNewEntryOpen additionally
                    //// enforces the configured 30-minute intraday entry cutoff.
                    //if (!_marketHours.IsNewEntryOpen())
                    //{
                    //    _commonService.ClearEntryWatchlist("EntryCutoffReached");
                    //    _logger.LogInformation("Skipping buy cycle: intraday entry cutoff reached. Time={Time} IST", candleCloseTime);
                    //    continue;
                    //}

                    _logger.LogInformation("Processing buy candle closing at {CandleCloseTime} IST", candleCloseTime.ToString("yyyy-MM-dd HH:mm:ss"));

                    var login = await _angel.GetLoginDataAsync();
                    var instruments = candidateInstruments ?? await _instrumentService.LoadInstruments();
                    var ownedStocks = await _commonService.GetOwnedStocksAsync();
                    var fetchedQuotes = await _commonService.GetQuotesAsync(instruments, login.JwtToken);
                    var quotes = await _commonService.GetTopQuotes(
                        fetchedQuotes,
                        ownedStocks,
                        _settings.Current.MaxCandidates);

                    if (candidateInstruments is null && quotes.Count > 0)
                    {
                        var selectedInstrumentKeys = quotes
                            .Select(quote => (
                                Exchange: quote.Exchange.Trim().ToUpperInvariant(),
                                Token: quote.SymbolToken.Trim().ToUpperInvariant()))
                            .ToHashSet();
                        candidateInstruments = instruments
                            .Where(instrument => selectedInstrumentKeys.Contains((
                                instrument.exch_seg.Trim().ToUpperInvariant(),
                                instrument.token.Trim().ToUpperInvariant())))
                            .ToList();

                        if (candidateInstruments.Count != selectedInstrumentKeys.Count)
                            throw new InvalidOperationException("Unable to map every initial top quote to its instrument.");

                        _logger.LogInformation(
                            "Initial quote scan complete. Subsequent scans will request only {CandidateCount} selected instruments.",
                            candidateInstruments.Count);
                    }

                    await _quotePublisher.PublishSnapshotAsync(quotes);

                    // Quote OHLC candles are persisted by GetTopQuotes and loaded from the candle store
                    // by PlaceBuyOrders for this candle-close entry evaluation.
                    _commonService.ConfigureEntryWatchlist(quotes, new Dictionary<string, List<Candle>>());
                    await _commonService.PlaceBuyOrders(
                        quotes.ToHashSet(),
                        new Dictionary<string, List<Candle>>(),
                        login.JwtToken);

                    _logger.LogInformation("ENTRY CYCLE READY Candidates={CandidateCount}; WebSocketSubscriptions=OwnedPositionsOnly",
                        quotes.Count);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error during buy candle-close processing.");
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
            }

            _logger.LogInformation("InitialBackgroundService stopped at {Time} IST", _commonService.GetIndianTime());
        }
    }
}
