using System.Collections.Concurrent;
using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Indicator;
using CodeName399.Kite.API.WebSocket.Interface;

namespace CodeName399.Kite.API.Application.Services;

public sealed class MarketCandleBuilder : BackgroundService
{
    private const int MaximumCandlesPerInstrument = 500;
    private static readonly TimeZoneInfo IndianTimeZone = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "India Standard Time" : "Asia/Kolkata");

    private readonly IAngelWebSocketClient _webSocket;
    private readonly ILogger<MarketCandleBuilder> _logger;
    private readonly CandleFileStoreService _candleStore;
    private readonly ConcurrentDictionary<string, InstrumentCandles> _candles =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _loadedTokens =
        new(StringComparer.OrdinalIgnoreCase);

    public MarketCandleBuilder(
        IAngelWebSocketClient webSocket,
        CandleFileStoreService candleStore,
        ILogger<MarketCandleBuilder> logger)
    {
        _webSocket = webSocket;
        _candleStore = candleStore;
        _logger = logger;
    }

    public async Task<List<Candle>> GetCompletedCandlesAsync(string symbolToken, DateTime candleCloseTime)
    {
        await EnsureLoadedAsync(symbolToken);
        var candles = GetCompletedCandles(symbolToken, candleCloseTime);
        if (candles.Count > 0)
            await _candleStore.SaveAsync(symbolToken, "", "ONE_MINUTE", candles);
        return candles;
    }

    public List<Candle> GetCompletedCandles(string symbolToken, DateTime candleCloseTime)
    {
        if (string.IsNullOrWhiteSpace(symbolToken)
            || !_candles.TryGetValue(symbolToken, out var instrumentCandles))
            return [];

        lock (instrumentCandles.Gate)
        {
            return instrumentCandles.ByMinute
                .Where(x => x.Key.AddMinutes(1) <= candleCloseTime)
                .Select(x => Copy(x.Value))
                .ToList();
        }
    }

    public async Task<List<Candle>> GetAggregatedCandlesAsync(string symbolToken, DateTime candleCloseTime, TimeSpan interval)
    {
        var minuteCandles = await GetCompletedCandlesAsync(symbolToken, candleCloseTime);
        if (minuteCandles.Count == 0)
            return [];

        if (interval == TimeSpan.FromMinutes(1))
            return minuteCandles;

        var grouped = minuteCandles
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

        return grouped;
    }

    private async Task EnsureLoadedAsync(string symbolToken)
    {
        if (string.IsNullOrWhiteSpace(symbolToken) || !_loadedTokens.TryAdd(symbolToken, 1))
            return;

        try
        {
            var stored = await _candleStore.GetAsync(symbolToken, "", "ONE_MINUTE");
            if (stored.Count == 0)
                return;

            var instrumentCandles = _candles.GetOrAdd(symbolToken, _ => new InstrumentCandles());
            lock (instrumentCandles.Gate)
            {
                foreach (var candle in stored)
                {
                    if (!instrumentCandles.ByMinute.ContainsKey(candle.Timestamp))
                        instrumentCandles.ByMinute.Add(candle.Timestamp, Copy(candle));
                }

                if (instrumentCandles.ByMinute.Count > 0)
                    instrumentCandles.LatestMinute = instrumentCandles.ByMinute.Keys.Max();
            }
        }
        catch (Exception ex)
        {
            _loadedTokens.TryRemove(symbolToken, out _);
            _logger.LogWarning(ex, "Failed to restore locally built candles. Token={Token}", symbolToken);
        }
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

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _webSocket.TickReceived += OnTickReceived;
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            _webSocket.TickReceived -= OnTickReceived;
        }
    }

    private void OnTickReceived(object? sender, MarketTick tick)
    {
        if (tick == null || string.IsNullOrWhiteSpace(tick.SymbolToken) || tick.Ltp <= 0m)
            return;

        if (tick.ExchangeTime == default)
        {
            _logger.LogWarning("Ignoring market tick without an exchange timestamp. Token={Token}", tick.SymbolToken);
            return;
        }

        _ = EnsureLoadedAsync(tick.SymbolToken);

        var exchangeTimeUtc = DateTime.SpecifyKind(tick.ExchangeTime, DateTimeKind.Utc);
        var marketTime = TimeZoneInfo.ConvertTimeFromUtc(exchangeTimeUtc, IndianTimeZone);
        var minute = new DateTime(
            marketTime.Year, marketTime.Month, marketTime.Day,
            marketTime.Hour, marketTime.Minute, 0, DateTimeKind.Unspecified);
        var instrumentCandles = _candles.GetOrAdd(tick.SymbolToken, _ => new InstrumentCandles());

        lock (instrumentCandles.Gate)
        {
            if (minute < instrumentCandles.LatestMinute)
            {
                _logger.LogDebug(
                    "Ignoring out-of-order market tick. Token={Token} TickMinute={TickMinute} LatestMinute={LatestMinute}",
                    tick.SymbolToken, minute, instrumentCandles.LatestMinute);
                return;
            }

            if (minute > instrumentCandles.LatestMinute)
            {
                instrumentCandles.LatestMinute = minute;
                instrumentCandles.EarliestTickTimeUtc = exchangeTimeUtc;
                instrumentCandles.LatestTickTimeUtc = exchangeTimeUtc;
                if (!instrumentCandles.HasPreviousDayVolume)
                    instrumentCandles.MinuteVolumeBaseline = tick.DayVolume;
                else if (tick.DayVolume < instrumentCandles.PreviousDayVolume)
                    instrumentCandles.MinuteVolumeBaseline = 0;
                else
                    instrumentCandles.MinuteVolumeBaseline = instrumentCandles.PreviousDayVolume;

                instrumentCandles.ByMinute.Add(minute, new Candle
                {
                    Timestamp = minute,
                    Open = tick.Ltp,
                    High = tick.Ltp,
                    Low = tick.Ltp,
                    Close = tick.Ltp,
                    Volume = tick.DayVolume - instrumentCandles.MinuteVolumeBaseline
                });

                instrumentCandles.PreviousDayVolume = tick.DayVolume;
                instrumentCandles.HasPreviousDayVolume = true;

                while (instrumentCandles.ByMinute.Count > MaximumCandlesPerInstrument)
                    instrumentCandles.ByMinute.Remove(instrumentCandles.ByMinute.Keys.First());
                return;
            }

            var candle = instrumentCandles.ByMinute[minute];
            candle.High = Math.Max(candle.High, tick.Ltp);
            candle.Low = Math.Min(candle.Low, tick.Ltp);
            if (exchangeTimeUtc < instrumentCandles.EarliestTickTimeUtc)
            {
                instrumentCandles.EarliestTickTimeUtc = exchangeTimeUtc;
                candle.Open = tick.Ltp;
            }
            if (tick.DayVolume < instrumentCandles.PreviousDayVolume)
            {
                instrumentCandles.MinuteVolumeBaseline = 0;
                candle.Volume = tick.DayVolume;
            }
            else
            {
                var baseline = instrumentCandles.MinuteVolumeBaseline;
                candle.Volume = tick.DayVolume >= baseline
                    ? tick.DayVolume - baseline
                    : 0m;
            }
            instrumentCandles.PreviousDayVolume = tick.DayVolume;
            if (exchangeTimeUtc >= instrumentCandles.LatestTickTimeUtc)
            {
                candle.Close = tick.Ltp;
                instrumentCandles.LatestTickTimeUtc = exchangeTimeUtc;
            }
        }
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
        public object Gate { get; } = new();
        public SortedDictionary<DateTime, Candle> ByMinute { get; } = new();
        public DateTime LatestMinute { get; set; }
        public DateTime EarliestTickTimeUtc { get; set; }
        public DateTime LatestTickTimeUtc { get; set; }
        public long MinuteVolumeBaseline { get; set; }
        public long PreviousDayVolume { get; set; }
        public bool HasPreviousDayVolume { get; set; }
    }
}
