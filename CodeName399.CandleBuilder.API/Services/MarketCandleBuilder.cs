using System.Collections.Concurrent;
using CodeName399.CandleBuilder.API.Domain;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class MarketCandleBuilder
{
    private const int MaximumCandlesPerInstrument = 500;
    private const string OneMinuteInterval = "ONE_MINUTE";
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

        var instrument = _instruments.GetOrAdd(symbolToken, _ => new InstrumentCandles());
        await instrument.Gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(symbolToken, instrument, cancellationToken);
            var candles = instrument.ByMinute
                .Where(pair => pair.Key.AddMinutes(1) <= candleCloseTime)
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
        var minuteCandles = await GetCompletedCandlesAsync(symbolToken, candleCloseTime, cancellationToken);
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
                if (bucketEnd > candleCloseTime)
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
                _logger.LogDebug(
                    "Ignoring out-of-order market tick. Token={Token} TickMinute={TickMinute} LatestMinute={LatestMinute}",
                    tick.SymbolToken,
                    minute,
                    instrument.LatestMinute);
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

                instrument.PreviousDayVolume = tick.DayVolume;
                instrument.HasPreviousDayVolume = true;
                while (instrument.ByMinute.Count > MaximumCandlesPerInstrument)
                    instrument.ByMinute.Remove(instrument.ByMinute.Keys.First());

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
            if (exchangeTimeUtc >= instrument.LatestTickTimeUtc)
            {
                candle.Close = tick.Ltp;
                instrument.LatestTickTimeUtc = exchangeTimeUtc;
            }
        }
        finally
        {
            instrument.Gate.Release();
        }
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
            instrument.LatestMinute = instrument.ByMinute.Keys.Max();
        instrument.Loaded = true;
    }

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
        public DateTime LatestMinute { get; set; }
        public DateTime EarliestTickTimeUtc { get; set; }
        public DateTime LatestTickTimeUtc { get; set; }
        public long MinuteVolumeBaseline { get; set; }
        public long PreviousDayVolume { get; set; }
        public bool HasPreviousDayVolume { get; set; }
        public bool Loaded { get; set; }
    }
}
