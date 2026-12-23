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
    private readonly ILogger<MarketCandleBuilder> _logger;
    private readonly ConcurrentDictionary<string, InstrumentCandles> _instruments =
        new(StringComparer.OrdinalIgnoreCase);

    public MarketCandleBuilder(CandleFileStoreService candleStore, ILogger<MarketCandleBuilder> logger)
    {
        _candleStore = candleStore;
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
        public DateTime LatestMinute { get; set; }
        public DateTime LastPublishedMinute { get; set; }
        public DateTime EarliestTickTimeUtc { get; set; }
        public DateTime LatestTickTimeUtc { get; set; }
        public long MinuteVolumeBaseline { get; set; }
        public long PreviousDayVolume { get; set; }
        public bool HasPreviousDayVolume { get; set; }
        public bool Loaded { get; set; }
    }
}
