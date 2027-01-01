using System.Collections.Concurrent;
using CodeName399.CandleBuilder.API.Domain;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class MarketCandleBuilder
{
    private const int MaximumCandlesPerInstrument = 500;
    private const string OneMinuteInterval = "ONE_MINUTE";
    private static readonly TimeSpan CandleCloseGracePeriod = TimeSpan.FromSeconds(2);
    private static readonly TimeZoneInfo IndianTimeZone = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "India Standard Time" : "Asia/Kolkata");

    private readonly CandleFileStoreService _candleStore;
    private readonly AngelOneHistoricalCandleService _historicalCandles;
    private readonly ILogger<MarketCandleBuilder> _logger;
    private readonly ConcurrentDictionary<string, InstrumentCandles> _instruments =
        new(StringComparer.OrdinalIgnoreCase);

    public MarketCandleBuilder(
        CandleFileStoreService candleStore,
        AngelOneHistoricalCandleService historicalCandles,
        ILogger<MarketCandleBuilder> logger)
    {
        _candleStore = candleStore;
        _historicalCandles = historicalCandles;
        _logger = logger;
    }

    public async Task<List<Candle>> GetCompletedCandlesAsync(
        string symbolToken,
        DateTime candleCloseTime,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(symbolToken))
            return [];

        var marketCloseTime = ToMarketTime(candleCloseTime);
        var closeTimeUtc = TimeZoneInfo.ConvertTimeToUtc(marketCloseTime, IndianTimeZone);
        var remainingGrace = closeTimeUtc + CandleCloseGracePeriod - DateTime.UtcNow;
        if (remainingGrace > TimeSpan.Zero)
            await Task.Delay(remainingGrace, cancellationToken);

        var instrument = _instruments.GetOrAdd(symbolToken, _ => new InstrumentCandles());
        await instrument.Gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(symbolToken, instrument, cancellationToken);
            var candles = instrument.ByMinute
                .Where(pair => pair.Key.AddMinutes(1) <= marketCloseTime)
                .Select(pair => Copy(pair.Value))
                .ToList();
            if (candles.Count > 0)
                await _candleStore.SaveAsync(symbolToken, OneMinuteInterval, candles, cancellationToken);
            return candles;
        }
        finally
        {
            instrument.Gate.Release();
        }
    }

    public async Task<List<Candle>> GetAggregatedCandlesAsync(
        string symbolToken,
        DateTime candleCloseTime,
        TimeSpan interval,
        CancellationToken cancellationToken = default)
    {
        var marketCloseTime = ToMarketTime(candleCloseTime);
        var minuteCandles = await GetCompletedCandlesAsync(symbolToken, marketCloseTime, cancellationToken);
        if (minuteCandles.Count == 0)
            return [];
        if (interval == TimeSpan.FromMinutes(1))
            return minuteCandles;
        if (interval <= TimeSpan.Zero || interval.TotalMinutes % 1 != 0)
            throw new ArgumentOutOfRangeException(nameof(interval), "Candle interval must be a positive whole number of minutes.");

        return minuteCandles
            .GroupBy(candle => GetBucketStart(candle.Timestamp, interval))
            .Select(group =>
            {
                var ordered = group.OrderBy(candle => candle.Timestamp).ToList();
                var bucketEnd = GetBucketStart(ordered[^1].Timestamp, interval).Add(interval);
                if (bucketEnd > marketCloseTime)
                    return null;

                return new Candle
                {
                    Timestamp = group.Key,
                    Open = ordered[0].Open,
                    High = ordered.Max(candle => candle.High),
                    Low = ordered.Min(candle => candle.Low),
                    Close = ordered[^1].Close,
                    Volume = ordered.Sum(candle => candle.Volume)
                };
            })
            .Where(candle => candle != null)
            .Select(candle => candle!)
            .OrderBy(candle => candle.Timestamp)
            .ToList();
    }

    public async Task<FootprintSnapshot?> GetFootprintSnapshotAsync(
        string symbolToken,
        string tradingSymbol,
        string exchange,
        DateTime candleCloseTime,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(symbolToken))
            return null;

        var marketCloseTime = ToMarketTime(candleCloseTime);
        var instrument = _instruments.GetOrAdd(symbolToken, _ => new InstrumentCandles());
        await instrument.Gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(symbolToken, instrument, cancellationToken);
            var latest = instrument.LatestTick;
            var completedMinutes = instrument.FootprintMinutes
                .Where(pair => pair.Key.AddMinutes(1) <= marketCloseTime)
                .Select(pair => ToPublicAggregate(pair.Value, pair.Key, true))
                .OrderBy(aggregate => aggregate.Timestamp)
                .TakeLast(500)
                .ToList();

            var minuteCandles = instrument.ByMinute
                .Where(pair => pair.Key.AddMinutes(1) <= marketCloseTime)
                .Select(pair => Copy(pair.Value))
                .OrderBy(candle => candle.Timestamp)
                .TakeLast(500)
                .ToList();

            var fiveMinuteCandles = minuteCandles
                .GroupBy(candle => GetBucketStart(candle.Timestamp, TimeSpan.FromMinutes(5)))
                .Select(group =>
                {
                    var ordered = group.OrderBy(candle => candle.Timestamp).ToList();
                    var start = group.Key;
                    var end = start.AddMinutes(5);
                    if (end > marketCloseTime)
                        return null;
                    return new Candle
                    {
                        Timestamp = start,
                        Open = ordered[0].Open,
                        High = ordered.Max(candle => candle.High),
                        Low = ordered.Min(candle => candle.Low),
                        Close = ordered[^1].Close,
                        Volume = ordered.Sum(candle => candle.Volume)
                    };
                })
                .Where(candle => candle != null)
                .Select(candle => candle!)
                .OrderBy(candle => candle.Timestamp)
                .TakeLast(500)
                .ToList();

            var latestFiveMinute = fiveMinuteCandles.Count > 0 ? fiveMinuteCandles[^1] : null;
            var bidDepth = latest?.BidDepth.Sum(level => (decimal)level.Quantity) ?? 0m;
            var askDepth = latest?.AskDepth.Sum(level => (decimal)level.Quantity) ?? 0m;
            decimal? depthImbalance = bidDepth + askDepth > 0m
                ? (bidDepth - askDepth) / (bidDepth + askDepth)
                : null;

            var nowUtc = DateTime.UtcNow;
            var localReceiveUtc = instrument.LatestLocalReceiveTimeUtc;
            var exchangeTimeUtc = instrument.LatestExchangeTimeUtc;
            var dataFresh = latest != null
                && exchangeTimeUtc != default
                && nowUtc - exchangeTimeUtc.ToUniversalTime() <= TimeSpan.FromSeconds(10);
            var depthValid = latest != null
                && latest.BidDepth.Count > 0
                && latest.AskDepth.Count > 0
                && latest.Bid > 0m
                && latest.Ask >= latest.Bid;

            var currentMinute = instrument.LatestMinute != default
                && instrument.FootprintMinutes.TryGetValue(instrument.LatestMinute, out var currentState)
                    ? ToPublicAggregate(currentState, instrument.LatestMinute, false)
                    : null;

            var buyPressure = instrument.EstimatedBuyPressure;
            var sellPressure = instrument.EstimatedSellPressure;
            var pressureTotal = buyPressure + sellPressure;
            var pressureDelta = pressureTotal > 0m
                ? 100m * (buyPressure - sellPressure) / pressureTotal
                : 0m;
            var estimatedCvd = instrument.EstimatedCVD;

            decimal? breakoutReference = completedMinutes.Count > 0
                ? completedMinutes[^1].High
                : minuteCandles.Count > 0
                    ? minuteCandles[^1].High
                    : null;

            var fiveMinuteBullish = latestFiveMinute != null && latestFiveMinute.Close > latestFiveMinute.Open;
            decimal? trigger = breakoutReference.HasValue
                ? breakoutReference.Value
                : null;

            return new FootprintSnapshot
            {
                SymbolToken = symbolToken,
                TradingSymbol = tradingSymbol,
                Exchange = exchange,
                DataMode = "ESTIMATED",
                EntryState = "WAIT",
                RejectionReason = !dataFresh
                    ? "STALE_MARKET_DATA"
                    : !depthValid ? "INVALID_OR_MISSING_DEPTH" : string.Empty,
                WebSocketConnected = latest != null,
                DataFresh = dataFresh,
                DepthValid = depthValid,
                SpreadValid = latest != null && latest.Spread > 0m,
                CrossedDepth = latest != null && latest.Bid > 0m && latest.Ask > 0m && latest.Ask < latest.Bid,
                CurrentMinuteValid = currentMinute?.CurrentIntervalValid == true,
                FiveMinuteStructureBullish = fiveMinuteBullish,
                LatestExchangeTimeUtc = exchangeTimeUtc,
                LatestLocalReceiveTimeUtc = localReceiveUtc,
                Ltp = latest?.Ltp ?? 0m,
                Bid = latest?.Bid ?? 0m,
                Ask = latest?.Ask ?? 0m,
                Spread = latest?.Spread ?? 0m,
                SpreadPercent = latest?.SpreadPercent ?? 0m,
                LastTradedQuantity = latest?.LastTradedQuantity ?? 0,
                CumulativeDayVolume = latest?.DayVolume ?? 0,
                CumulativeVolumeBaseline = instrument.MinuteVolumeBaseline,
                CumulativeVolumeIncrement = instrument.LastCumulativeVolumeIncrement,
                CumulativeVolumeReset = instrument.CumulativeVolumeReset,
                CurrentMinute = currentMinute,
                CompletedMinutes = completedMinutes,
                FiveMinuteCandles = fiveMinuteCandles,
                LatestCompletedFiveMinuteCandle = latestFiveMinute,
                BidDepth = bidDepth,
                AskDepth = askDepth,
                DepthImbalance = depthImbalance,
                EstimatedBuyPressure = buyPressure,
                EstimatedSellPressure = sellPressure,
                EstimatedDelta = pressureTotal > 0m ? buyPressure - sellPressure : null,
                EstimatedDeltaPercent = pressureTotal > 0m ? pressureDelta : null,
                EstimatedCVD = estimatedCvd,
                EstimatedPressureDeltaPercent = pressureDelta,
                EstimatedDeltaAvailable = pressureTotal > 0m,
                TickSize = null,
                AbsorptionZoneLow = null,
                AbsorptionZoneHigh = null,
                AbsorptionScore = 0m,
                AbsorptionState = "UNAVAILABLE",
                EntryTriggerPrice = trigger,
                BreakoutReferenceHigh = breakoutReference,
                EntryTriggerState = trigger.HasValue ? "WAITING_FOR_PRICE_CONFIRMATION" : "UNAVAILABLE"
            };
        }
        finally
        {
            instrument.Gate.Release();
        }
    }

    public async Task<List<CompletedMarketCandle>> GetNewlyCompletedCandlesAsync(
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        var marketTime = TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(utcNow, DateTimeKind.Utc),
            IndianTimeZone);
        var completedThrough = marketTime - CandleCloseGracePeriod;
        var completed = new List<CompletedMarketCandle>();

        foreach (var (symbolToken, instrument) in _instruments)
        {
            await instrument.Gate.WaitAsync(cancellationToken);
            try
            {
                await EnsureLoadedAsync(symbolToken, instrument, cancellationToken);
                var newlyCompleted = instrument.ByMinute
                    .Where(pair => pair.Key.AddMinutes(1) <= completedThrough
                        && pair.Key > instrument.LastPublishedMinute)
                    .Select(pair => Copy(pair.Value))
                    .OrderBy(candle => candle.Timestamp)
                    .ToList();

                if (newlyCompleted.Count == 0)
                    continue;

                await _candleStore.SaveAsync(symbolToken, OneMinuteInterval, newlyCompleted, cancellationToken);
                instrument.LastPublishedMinute = newlyCompleted[^1].Timestamp;
                completed.AddRange(newlyCompleted.Select(candle => new CompletedMarketCandle(symbolToken, candle)));
            }
            finally
            {
                instrument.Gate.Release();
            }
        }

        return completed;
    }

    public async Task ProcessTickAsync(MarketTick tick, CancellationToken cancellationToken = default)
    {
        if (tick == null || string.IsNullOrWhiteSpace(tick.SymbolToken) || tick.Ltp <= 0m)
            return;
        if (tick.ExchangeTime == default)
        {
            _logger.LogWarning("Ignoring market tick without an exchange timestamp. Token={Token}", tick.SymbolToken);
            return;
        }

        var instrument = _instruments.GetOrAdd(tick.SymbolToken, _ => new InstrumentCandles());
        await instrument.Gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(tick.SymbolToken, instrument, cancellationToken);

            instrument.LatestTick = tick;
            instrument.LatestExchangeTimeUtc = tick.ExchangeTime;
            instrument.LatestLocalReceiveTimeUtc = DateTime.UtcNow;

            if (instrument.HasCumulativeVolumeBaseline)
            {
                if (tick.DayVolume < instrument.PreviousCumulativeVolume)
                {
                    instrument.CumulativeVolumeReset = true;
                    instrument.LastCumulativeVolumeIncrement = 0;
                    instrument.MinuteVolumeBaseline = tick.DayVolume;
                    instrument.EstimatedCVD = 0m;
                }
                else
                {
                    instrument.CumulativeVolumeReset = false;
                    instrument.LastCumulativeVolumeIncrement = tick.DayVolume - instrument.PreviousCumulativeVolume;
                }
            }
            else
            {
                instrument.CumulativeVolumeReset = false;
                instrument.LastCumulativeVolumeIncrement = 0;
                instrument.MinuteVolumeBaseline = tick.DayVolume;
            }
            instrument.PreviousCumulativeVolume = tick.DayVolume;
            instrument.HasCumulativeVolumeBaseline = true;

            var exchangeTimeUtc = DateTime.SpecifyKind(tick.ExchangeTime, DateTimeKind.Utc);
            var marketTime = TimeZoneInfo.ConvertTimeFromUtc(exchangeTimeUtc, IndianTimeZone);
            var minute = new DateTime(
                marketTime.Year,
                marketTime.Month,
                marketTime.Day,
                marketTime.Hour,
                marketTime.Minute,
                0,
                DateTimeKind.Unspecified);
            await EnsureHistoricalCandlesAsync(
                tick.SymbolToken,
                tick.ExchangeType == 3 ? "BSE" : "NSE",
                instrument,
                minute,
                cancellationToken);

            if (minute > instrument.LatestMinute)
            {
                instrument.EstimatedBuyPressure = 0m;
                instrument.EstimatedSellPressure = 0m;
                instrument.EstimatedCVD = 0m;
            }

            var previousLtp = instrument.PreviousLtp;
            instrument.PreviousLtp = tick.Ltp;
            if (previousLtp > 0m)
            {
                var buying = tick.Ltp > previousLtp
                    && tick.Ask > 0m && tick.Ltp >= tick.Ask;
                var selling = tick.Ltp < previousLtp
                    && tick.Bid > 0m && tick.Ltp <= tick.Bid;
                if (buying)
                {
                    instrument.EstimatedBuyPressure += 1m;
                    instrument.EstimatedCVD += 1m;
                    if (instrument.FootprintMinutes.TryGetValue(minute, out var pressureMinute))
                        pressureMinute.EstimatedBuyPressure += 1m;
                }
                else if (selling)
                {
                    instrument.EstimatedSellPressure += 1m;
                    instrument.EstimatedCVD -= 1m;
                    if (instrument.FootprintMinutes.TryGetValue(minute, out var pressureMinute))
                        pressureMinute.EstimatedSellPressure += 1m;
                }
            }

            if (minute < instrument.LatestMinute)
            {
                if (minute <= instrument.LastPublishedMinute
                    || !instrument.ByMinute.TryGetValue(minute, out var lateCandle))
                {
                    _logger.LogDebug(
                        "Ignoring finalized or unavailable out-of-order market tick. Token={Token} TickMinute={TickMinute} LatestMinute={LatestMinute} LastPublishedMinute={LastPublishedMinute}",
                        tick.SymbolToken,
                        minute,
                        instrument.LatestMinute,
                        instrument.LastPublishedMinute);
                    return;
                }

                UpdateLateTick(instrument, minute, lateCandle, tick, exchangeTimeUtc);
                return;
            }

            if (minute > instrument.LatestMinute)
            {
                instrument.LatestMinute = minute;
                instrument.EarliestTickTimeUtc = exchangeTimeUtc;
                instrument.LatestTickTimeUtc = exchangeTimeUtc;
                if (!instrument.HasPreviousDayVolume)
                    instrument.MinuteVolumeBaseline = tick.DayVolume;
                else if (tick.DayVolume < instrument.PreviousDayVolume)
                    instrument.MinuteVolumeBaseline = 0;
                else
                    instrument.MinuteVolumeBaseline = instrument.PreviousDayVolume;

                instrument.ByMinute.Add(minute, new Candle
                {
                    Timestamp = minute,
                    Open = tick.Ltp,
                    High = tick.Ltp,
                    Low = tick.Ltp,
                    Close = tick.Ltp,
                    Volume = tick.DayVolume - instrument.MinuteVolumeBaseline
                });
                instrument.MinuteTickTimes[minute] = (exchangeTimeUtc, exchangeTimeUtc);
                instrument.MinuteVolumeBaselines[minute] = instrument.MinuteVolumeBaseline;
                instrument.FootprintMinutes[minute] = CreateFootprintState(tick, instrument, minute);
                instrument.MinutePreviousDayVolumes[minute] = tick.DayVolume;

                instrument.PreviousDayVolume = tick.DayVolume;
                instrument.HasPreviousDayVolume = true;
                while (instrument.ByMinute.Count > MaximumCandlesPerInstrument)
                {
                    var oldestMinute = instrument.ByMinute.Keys.First();
                    instrument.ByMinute.Remove(oldestMinute);
                    instrument.MinuteTickTimes.Remove(oldestMinute);
                    instrument.MinuteVolumeBaselines.Remove(oldestMinute);
                    instrument.MinutePreviousDayVolumes.Remove(oldestMinute);
                }

                var closedCandles = instrument.ByMinute
                    .Where(pair => pair.Key.AddMinutes(1) <= minute)
                    .Select(pair => Copy(pair.Value))
                    .ToList();
                if (closedCandles.Count > 0)
                    await _candleStore.SaveAsync(tick.SymbolToken, OneMinuteInterval, closedCandles, cancellationToken);
                return;
            }

            var candle = instrument.ByMinute[minute];
            if (!instrument.FootprintMinutes.TryGetValue(minute, out var footprint))
            {
                footprint = CreateFootprintState(tick, instrument, minute);
                instrument.FootprintMinutes[minute] = footprint;
            }
            UpdateFootprintState(footprint, tick, instrument, minute);
            candle.High = Math.Max(candle.High, tick.Ltp);
            candle.Low = Math.Min(candle.Low, tick.Ltp);
            if (exchangeTimeUtc < instrument.EarliestTickTimeUtc)
            {
                instrument.EarliestTickTimeUtc = exchangeTimeUtc;
                candle.Open = tick.Ltp;
            }
            if (tick.DayVolume < instrument.PreviousDayVolume)
            {
                instrument.MinuteVolumeBaseline = 0;
                candle.Volume = tick.DayVolume;
            }
            else
            {
                candle.Volume = tick.DayVolume >= instrument.MinuteVolumeBaseline
                    ? tick.DayVolume - instrument.MinuteVolumeBaseline
                    : 0m;
            }

            instrument.PreviousDayVolume = tick.DayVolume;
            instrument.MinuteVolumeBaselines[minute] = instrument.MinuteVolumeBaseline;
            if (!instrument.FootprintMinutes.TryGetValue(minute, out var footprintState))
            {
                footprintState = CreateFootprintState(tick, instrument, minute);
                instrument.FootprintMinutes[minute] = footprintState;
            }
            UpdateFootprintState(footprintState, tick, instrument, minute);
            instrument.MinutePreviousDayVolumes[minute] = tick.DayVolume;
            var tickTimes = instrument.MinuteTickTimes.GetValueOrDefault(minute, (exchangeTimeUtc, exchangeTimeUtc));
            if (exchangeTimeUtc < tickTimes.Item1)
            {
                tickTimes.Item1 = exchangeTimeUtc;
                candle.Open = tick.Ltp;
                instrument.EarliestTickTimeUtc = exchangeTimeUtc;
            }
            if (exchangeTimeUtc >= tickTimes.Item2)
            {
                tickTimes.Item2 = exchangeTimeUtc;
                candle.Close = tick.Ltp;
                instrument.LatestTickTimeUtc = exchangeTimeUtc;
            }
            instrument.MinuteTickTimes[minute] = tickTimes;
        }
        finally
        {
            instrument.Gate.Release();
        }
    }

    private static void UpdateLateTick(
        InstrumentCandles instrument,
        DateTime minute,
        Candle candle,
        MarketTick tick,
        DateTime exchangeTimeUtc)
    {
        candle.High = Math.Max(candle.High, tick.Ltp);
        candle.Low = Math.Min(candle.Low, tick.Ltp);
        var tickTimes = instrument.MinuteTickTimes.GetValueOrDefault(minute, (exchangeTimeUtc, exchangeTimeUtc));
        if (exchangeTimeUtc < tickTimes.Item1)
        {
            tickTimes.Item1 = exchangeTimeUtc;
            candle.Open = tick.Ltp;
        }
        if (exchangeTimeUtc >= tickTimes.Item2)
        {
            tickTimes.Item2 = exchangeTimeUtc;
            candle.Close = tick.Ltp;
            if (instrument.MinuteVolumeBaselines.TryGetValue(minute, out var baseline))
            {
                var previousDayVolume = instrument.MinutePreviousDayVolumes.GetValueOrDefault(minute, tick.DayVolume);
                if (tick.DayVolume < previousDayVolume)
                {
                    baseline = 0;
                    instrument.MinuteVolumeBaselines[minute] = baseline;
                }
                candle.Volume = tick.DayVolume >= baseline ? tick.DayVolume - baseline : 0m;
                instrument.MinutePreviousDayVolumes[minute] = tick.DayVolume;
            }
        }
        instrument.MinuteTickTimes[minute] = tickTimes;
    }

    private async Task EnsureLoadedAsync(
        string symbolToken,
        InstrumentCandles instrument,
        CancellationToken cancellationToken)
    {
        if (instrument.Loaded)
            return;

        var storedCandles = await _candleStore.GetAsync(symbolToken, OneMinuteInterval, cancellationToken);
        foreach (var candle in storedCandles)
            instrument.ByMinute.TryAdd(candle.Timestamp, Copy(candle));
        if (instrument.ByMinute.Count > 0)
        {
            instrument.LatestMinute = instrument.ByMinute.Keys.Max();
            instrument.LastPublishedMinute = instrument.LatestMinute;
        }
        instrument.Loaded = true;
    }

    private async Task EnsureHistoricalCandlesAsync(
        string symbolToken,
        string exchange,
        InstrumentCandles instrument,
        DateTime currentMinute,
        CancellationToken cancellationToken)
    {
        var marketOpen = currentMinute.Date.AddHours(9).AddMinutes(15);
        if (currentMinute <= marketOpen)
            return;

        if (instrument.HistoricalCoverageDate != currentMinute.Date)
        {
            instrument.HistoricalCoverageDate = currentMinute.Date;
            instrument.HistoricalCoverageThrough = marketOpen;
        }

        var checkFrom = instrument.HistoricalCoverageThrough;
        if (currentMinute <= checkFrom)
            return;

        var missingCount = 0;
        var firstMissing = DateTime.MinValue;
        for (var timestamp = checkFrom; timestamp < currentMinute; timestamp = timestamp.AddMinutes(1))
        {
            if (!instrument.ByMinute.ContainsKey(timestamp))
            {
                if (firstMissing == DateTime.MinValue)
                    firstMissing = timestamp;
                missingCount++;
            }
        }

        if (missingCount == 0)
        {
            instrument.HistoricalCoverageThrough = currentMinute;
            return;
        }

        if (DateTime.UtcNow < instrument.HistoricalRetryAfterUtc)
            return;
        instrument.HistoricalRetryAfterUtc = DateTime.UtcNow.AddSeconds(30);

        _logger.LogInformation(
            "Missing minute candles detected; requesting historical backfill. Token={Token} Exchange={Exchange} From={From} To={To} MissingMinutes={MissingMinutes}",
            symbolToken,
            exchange,
            firstMissing,
            currentMinute,
            missingCount);

        List<Candle> downloaded;
        try
        {
            downloaded = await _historicalCandles.GetOneMinuteCandlesAsync(
                symbolToken,
                exchange,
                firstMissing,
                currentMinute,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Historical candle backfill failed; continuing to build candles from ticks. Token={Token} From={From} To={To}",
                symbolToken,
                firstMissing,
                currentMinute);
            return;
        }

        var added = downloaded
            .Where(candle => candle.Timestamp.Date == currentMinute.Date
                && candle.Timestamp >= firstMissing
                && candle.Timestamp < currentMinute)
            .GroupBy(candle => candle.Timestamp)
            .Select(group => group.Last())
            .Where(candle => !instrument.ByMinute.ContainsKey(candle.Timestamp))
            .OrderBy(candle => candle.Timestamp)
            .ToList();

        if (added.Count > 0)
        {
            await _candleStore.SaveAsync(symbolToken, OneMinuteInterval, added, cancellationToken);
            foreach (var candle in added)
                instrument.ByMinute.Add(candle.Timestamp, Copy(candle));

            if (added[^1].Timestamp > instrument.LatestMinute)
                instrument.LatestMinute = added[^1].Timestamp;
            if (instrument.LatestMinute > instrument.LastPublishedMinute)
                instrument.LastPublishedMinute = instrument.LatestMinute;
        }

        var coverageThrough = checkFrom;
        while (coverageThrough < currentMinute && instrument.ByMinute.ContainsKey(coverageThrough))
            coverageThrough = coverageThrough.AddMinutes(1);
        instrument.HistoricalCoverageThrough = coverageThrough;
        var missingAfterDownload = 0;
        for (var timestamp = coverageThrough; timestamp < currentMinute; timestamp = timestamp.AddMinutes(1))
            if (!instrument.ByMinute.ContainsKey(timestamp))
                missingAfterDownload++;
        _logger.LogInformation(
            "Historical candle backfill applied. Token={Token} Downloaded={Downloaded} Added={Added} MissingAfterDownload={MissingAfterDownload} Through={Through}",
            symbolToken,
            downloaded.Count,
            added.Count,
            missingAfterDownload,
            coverageThrough);
    }

    private static DateTime ToMarketTime(DateTime timestamp) => timestamp.Kind == DateTimeKind.Utc
        ? TimeZoneInfo.ConvertTimeFromUtc(timestamp, IndianTimeZone)
        : DateTime.SpecifyKind(timestamp, DateTimeKind.Unspecified);

    private static DateTime GetBucketStart(DateTime timestamp, TimeSpan interval)
    {
        if (interval == TimeSpan.FromDays(1))
            return timestamp.Date;

        var minutes = (int)interval.TotalMinutes;
        return new DateTime(
            timestamp.Year,
            timestamp.Month,
            timestamp.Day,
            timestamp.Hour,
            timestamp.Minute / minutes * minutes,
            0,
            DateTimeKind.Unspecified);
    }

    private static FootprintMinuteAggregate ToPublicAggregate(
        FootprintMinuteState state,
        DateTime timestamp,
        bool isComplete)
    {
        var depthTotal = state.BidDepth + state.AskDepth;
        return new FootprintMinuteAggregate
        {
            Timestamp = timestamp,
            IsComplete = isComplete,
            Open = state.Open,
            High = state.High,
            Low = state.Low,
            Close = state.Close,
            Volume = state.Volume,
            CumulativeVolumeBaseline = state.CumulativeVolumeBaseline,
            CumulativeVolumeIncrement = state.CumulativeVolumeIncrement,
            BidDepth = state.BidDepth,
            AskDepth = state.AskDepth,
            DepthImbalance = depthTotal > 0m ? (state.BidDepth - state.AskDepth) / depthTotal : null,
            EstimatedBuyPressure = state.EstimatedBuyPressure,
            EstimatedSellPressure = state.EstimatedSellPressure,
            DataFresh = state.DataFresh,
            DepthValid = state.DepthValid,
            CurrentIntervalValid = state.CurrentIntervalValid,
            DataMode = "ESTIMATED"
        };
    }

    private static FootprintMinuteState CreateFootprintState(
        MarketTick tick,
        InstrumentCandles instrument,
        DateTime minute)
    {
        var state = new FootprintMinuteState
        {
            Open = tick.Ltp,
            High = tick.Ltp,
            Low = tick.Ltp,
            Close = tick.Ltp,
            Volume = instrument.LastCumulativeVolumeIncrement,
            CumulativeVolumeBaseline = instrument.MinuteVolumeBaseline,
            CumulativeVolumeIncrement = instrument.LastCumulativeVolumeIncrement,
            BidDepth = tick.BidDepth.Sum(level => (decimal)level.Quantity),
            AskDepth = tick.AskDepth.Sum(level => (decimal)level.Quantity),
            DataFresh = true,
            DepthValid = tick.BidDepth.Count > 0 && tick.AskDepth.Count > 0 && tick.Bid > 0m && tick.Ask >= tick.Bid,
            CurrentIntervalValid = tick.Ltp > 0m
        };
        return state;
    }

    private static void UpdateFootprintState(
        FootprintMinuteState state,
        MarketTick tick,
        InstrumentCandles instrument,
        DateTime minute)
    {
        state.High = Math.Max(state.High, tick.Ltp);
        state.Low = Math.Min(state.Low, tick.Ltp);
        state.Close = tick.Ltp;
        state.Volume = instrument.LastCumulativeVolumeIncrement > 0
            ? state.Volume + instrument.LastCumulativeVolumeIncrement
            : state.Volume;
        state.CumulativeVolumeBaseline = instrument.MinuteVolumeBaseline;
        state.CumulativeVolumeIncrement = instrument.LastCumulativeVolumeIncrement;
        state.BidDepth = tick.BidDepth.Sum(level => (decimal)level.Quantity);
        state.AskDepth = tick.AskDepth.Sum(level => (decimal)level.Quantity);
        state.DataFresh = instrument.LatestExchangeTimeUtc != default
            && DateTime.UtcNow - instrument.LatestExchangeTimeUtc.ToUniversalTime() <= TimeSpan.FromSeconds(10);
        state.DepthValid = tick.BidDepth.Count > 0
            && tick.AskDepth.Count > 0
            && tick.Bid > 0m
            && tick.Ask >= tick.Bid;
        state.CurrentIntervalValid = tick.Ltp > 0m && state.DataFresh && state.DepthValid;

    }

    private static Candle Copy(Candle candle) => new()
    {
        Timestamp = candle.Timestamp,
        Open = candle.Open,
        High = candle.High,
        Low = candle.Low,
        Close = candle.Close,
        Volume = candle.Volume
    };

    private sealed class InstrumentCandles
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public SortedDictionary<DateTime, Candle> ByMinute { get; } = new();
        public Dictionary<DateTime, (DateTime, DateTime)> MinuteTickTimes { get; } = new();
        public Dictionary<DateTime, long> MinuteVolumeBaselines { get; } = new();
        public Dictionary<DateTime, long> MinutePreviousDayVolumes { get; } = new();
        public SortedDictionary<DateTime, FootprintMinuteState> FootprintMinutes { get; } = new();
        public DateTime LatestMinute { get; set; }
        public DateTime LastPublishedMinute { get; set; }
        public DateTime HistoricalCoverageDate { get; set; }
        public DateTime HistoricalCoverageThrough { get; set; }
        public DateTime HistoricalRetryAfterUtc { get; set; }
        public DateTime EarliestTickTimeUtc { get; set; }
        public DateTime LatestTickTimeUtc { get; set; }
        public long MinuteVolumeBaseline { get; set;}
        public long PreviousDayVolume { get; set; }
        public bool HasPreviousDayVolume { get; set; }
        public bool Loaded { get; set; }
        public MarketTick? LatestTick { get; set; }
        public DateTime LatestExchangeTimeUtc { get; set; }
        public DateTime LatestLocalReceiveTimeUtc { get; set; }
        public decimal PreviousLtp { get; set; }
        public decimal EstimatedBuyPressure { get; set; }
        public decimal EstimatedSellPressure { get; set; }
        public decimal EstimatedCVD { get; set; }
        public long PreviousCumulativeVolume { get; set; }
        public long LastCumulativeVolumeIncrement { get; set; }
        public bool HasCumulativeVolumeBaseline { get; set; }
        public bool CumulativeVolumeReset { get; set; }
    }

    private sealed class FootprintMinuteState
    {
        public decimal Open { get; set; }
        public decimal High { get; set; }
        public decimal Low { get; set; }
        public decimal Close { get; set; }
        public decimal Volume { get; set; }
        public long CumulativeVolumeBaseline { get; set; }
        public long CumulativeVolumeIncrement { get; set; }
        public decimal BidDepth { get; set; }
        public decimal AskDepth { get; set; }
        public decimal EstimatedBuyPressure { get; set; }
        public decimal EstimatedSellPressure { get; set; }
        public bool DataFresh { get; set; }
        public bool DepthValid { get; set; }
        public bool CurrentIntervalValid { get; set; }
    }
}
