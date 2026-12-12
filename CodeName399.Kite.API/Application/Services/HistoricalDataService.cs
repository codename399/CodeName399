using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using CodeName399.Kite.API.Models.Indicator;
using CodeName399.Kite.API.Services;

namespace CodeName399.Kite.API.Application.Services;

public sealed class HistoricalDataService
{
    private static readonly IReadOnlyDictionary<string, TimeSpan> CacheDurations = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase)
    {
        ["ONE_MINUTE"] = TimeSpan.FromMinutes(1),
        ["FIVE_MINUTE"] = TimeSpan.FromMinutes(5),
        ["FIFTEEN_MINUTE"] = TimeSpan.FromMinutes(15),
        ["THIRTY_MINUTE"] = TimeSpan.FromMinutes(30),
        ["ONE_HOUR"] = TimeSpan.FromHours(1),
        ["ONE_DAY"] = TimeSpan.FromHours(12)
    };

    private readonly IAngelOneService _angel;
    private readonly CandleFileStoreService _candleStore;
    private readonly IMemoryCache _cache;
    private readonly MarketClock _clock;
    private readonly RawMarketDataArchiveService _rawMarketData;
    private readonly ILogger<HistoricalDataService> _logger;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);

    public HistoricalDataService(
        IAngelOneService angel,
        CandleFileStoreService candleStore,
        IMemoryCache cache,
        MarketClock clock,
        RawMarketDataArchiveService rawMarketData,
        ILogger<HistoricalDataService> logger)
    {
        _angel = angel;
        _candleStore = candleStore;
        _cache = cache;
        _clock = clock;
        _rawMarketData = rawMarketData;
        _logger = logger;
    }

    public async Task<List<Candle>> GetOrRefreshAsync(
        string token,
        string symbol,
        string interval,
        string exchange = "NSE")
    {
        if (string.IsNullOrWhiteSpace(token))
            return [];

        var normalizedInterval = string.IsNullOrWhiteSpace(interval) ? "ONE_MINUTE" : interval.Trim().ToUpperInvariant();
        var key = $"HIST_{exchange}_{token}_{normalizedInterval}";
        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (_cache.TryGetValue(key, out List<Candle>? cached)
                && cached is { Count: > 0 }
                && !IsRefreshDue(cached, normalizedInterval))
                return cached;

            var existing = cached is { Count: > 0 }
                ? cached
                : await _candleStore.GetAsync(token, symbol, normalizedInterval);

            var candles = existing.Count == 0
                ? await LoadAsync(token, normalizedInterval, exchange)
                : await RefreshAsync(token, normalizedInterval, existing, exchange);

            if (candles.Count > 0)
            {
                if (existing.Count == 0 || !ReferenceEquals(candles, existing))
                    await _candleStore.SaveAsync(token, symbol, normalizedInterval, candles);

                _cache.Set(key, candles, GetCacheDuration(normalizedInterval));
            }

            return candles;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<List<Candle>> LoadAsync(string token, string interval, string exchange)
    {
        var to = _clock.Now;
        var from = interval switch
        {
            "ONE_MINUTE" => to.AddDays(-3),
            "FIVE_MINUTE" => to.AddDays(-7),
            "FIFTEEN_MINUTE" => to.AddDays(-20),
            "THIRTY_MINUTE" => to.AddDays(-40),
            "ONE_HOUR" => to.AddDays(-90),
            "ONE_DAY" => to.AddYears(-1),
            _ => to.AddDays(-7)
        };

        return await DownloadAsync(token, interval, from, to, exchange);
    }

    private async Task<List<Candle>> RefreshAsync(
        string token,
        string interval,
        List<Candle> existing,
        string exchange)
    {
        var ordered = Normalize(existing);
        if (ordered.Count == 0)
            return await LoadAsync(token, interval, exchange);

        var latest = ordered[^1].Timestamp;
        var expectedGap = GetIntervalDuration(interval);
        if (_clock.Now - latest < expectedGap)
            return existing;

        var fresh = await DownloadAsync(token, interval, latest - expectedGap, _clock.Now, exchange);
        if (fresh.Count == 0)
            return existing;

        return Normalize(ordered.Concat(fresh)).TakeLast(500).ToList();
    }

    private async Task<List<Candle>> DownloadAsync(
        string token,
        string interval,
        DateTime from,
        DateTime to,
        string exchange)
    {
        var candles = await _angel.DownloadHistoricalCandlesAsync(token, interval, from, to, exchange);
        if (candles.Count == 0)
            return [];

        try
        {
            await _rawMarketData.RecordHistoricalCandlesAsync(token, exchange, interval, candles);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to archive raw historical candles. Token={Token}, Interval={Interval}", token, interval);
        }

        _logger.LogDebug(
            "Loaded {Count} historical candles. Token={Token}, Interval={Interval}, From={From}, To={To}",
            candles.Count,
            token,
            interval,
            candles[0].Timestamp,
            candles[^1].Timestamp);
        return Normalize(candles);
    }

    private bool IsRefreshDue(IReadOnlyList<Candle> candles, string interval)
    {
        var latest = candles.Max(c => c.Timestamp);
        return _clock.Now - latest >= GetIntervalDuration(interval);
    }

    private static List<Candle> Normalize(IEnumerable<Candle> candles) => candles
        .Where(c => c != null && c.Open > 0m && c.High > 0m && c.Low > 0m
            && c.Close > 0m && c.High >= c.Low && c.Volume >= 0m)
        .GroupBy(c => c.Timestamp)
        .Select(g => g.Last())
        .OrderBy(c => c.Timestamp)
        .ToList();

    private static TimeSpan GetCacheDuration(string interval) =>
        CacheDurations.TryGetValue(interval, out var duration) ? duration : TimeSpan.FromMinutes(5);

    private static TimeSpan GetIntervalDuration(string interval) => interval switch
    {
        "ONE_MINUTE" => TimeSpan.FromMinutes(1),
        "FIVE_MINUTE" => TimeSpan.FromMinutes(5),
        "FIFTEEN_MINUTE" => TimeSpan.FromMinutes(15),
        "THIRTY_MINUTE" => TimeSpan.FromMinutes(30),
        "ONE_HOUR" => TimeSpan.FromHours(1),
        "ONE_DAY" => TimeSpan.FromDays(1),
        _ => TimeSpan.FromMinutes(1)
    };
}
