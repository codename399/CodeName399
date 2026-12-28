using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Configuration;
using CodeName399.Kite.API.Models.Enum;
using CodeName399.Kite.API.Models.Indicator;
using System.Collections.Concurrent;

namespace CodeName399.Kite.API.Application.Services;

/// <summary>Evaluates 15-minute structure, 5-minute pullbacks, and 1-minute bullish recovery.</summary>
public static class EntryStrategyService
{
    private static readonly ConcurrentDictionary<string, DateTime> LastEnteredCandle = new(StringComparer.OrdinalIgnoreCase);

    public static bool TryGetEntryReason(
        MarketQuoteData quote,
        List<Candle> candles,
        TradingConfiguration configuration,
        out decimal entryPrice,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var execution = NormalizeCandles(candles);
        entryPrice = quote?.Ask > 0m
            ? quote.Ask
            : quote?.Ltp > 0m
                ? quote.Ltp
                : execution.Count > 0 ? execution[^1].Close : 0m;

        if (execution.Count < 6)
        {
            reason = $"InsufficientExecutionCandles Required=6, Loaded={execution.Count}";
            return false;
        }

        var fiveMinute = AggregateCandles(execution, TimeSpan.FromMinutes(5));
        var fifteenMinute = AggregateCandles(execution, TimeSpan.FromMinutes(15));

        if (fiveMinute.Count < 6)
        {
            reason = $"InsufficientFiveMinuteCandles Required=6, Loaded={fiveMinute.Count}";
            return false;
        }
        if (fifteenMinute.Count < 6)
        {
            reason = $"InsufficientFifteenMinuteCandles Required=6, Loaded={fifteenMinute.Count}";
            return false;
        }

        var fifteenMinuteTrend = HasHigherHighsAndHigherLows(fifteenMinute);
        var fiveMinuteTrend = HasHigherHighsAndHigherLows(fiveMinute);

        var fiveMinuteLatest = fiveMinute[^1];
        var previousFiveMinuteSwingLow = fiveMinute.Count >= 4
            ? fiveMinute.Skip(fiveMinute.Count - 4).Take(3).Min(c => c.Low)
            : fiveMinute[^2].Low;
        var pullback = fiveMinuteLatest.Close < fiveMinuteLatest.Open
            && fiveMinuteLatest.Low >= previousFiveMinuteSwingLow;

        var latest = execution[^1];
        var bullishRecovery = latest.Close > latest.Open
            && latest.Close > latest.High - (latest.High - latest.Low) * 0.5m
            && latest.Close > execution[^2].High;

        var emaStackAligned = quote?.Ema5 > 0m
            && quote.Ema9 > 0m
            && quote.Ema21 > 0m
            && latest.Close > quote.Ema5
            && quote.Ema5 > quote.Ema9
            && quote.Ema9 > quote.Ema21;

        var priorRecoveryVolumeCandles = execution.Count >= 4
            ? execution.Skip(execution.Count - 4).Take(3).ToList()
            : [];
        var recoveryVolumeConfirmed = priorRecoveryVolumeCandles.Count == 3
            && priorRecoveryVolumeCandles.Average(candle => (decimal)candle.Volume) > 0m
            && latest.Volume >= priorRecoveryVolumeCandles.Average(candle => (decimal)candle.Volume);

        if (!fifteenMinuteTrend)
        {
            reason = $"RejectedFifteenMinuteHigherHighHigherLow Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}";
            return false;
        }
        if (!fiveMinuteTrend)
        {
            reason = $"RejectedFiveMinuteUptrendStructure Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}";
            return false;
        }
        if (!pullback)
        {
            reason = $"WaitingForTemporaryFiveMinutePullback Timestamp={latest.Timestamp:O}, FiveMinuteClose={fiveMinuteLatest.Close:F6}, FiveMinuteLow={fiveMinuteLatest.Low:F6}, PreviousSwingLow={previousFiveMinuteSwingLow:F6}";
            return false;
        }
        if (!bullishRecovery)
        {
            reason = $"WaitingForOneMinuteBullishRecovery Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, Open={latest.Open:F6}, PreviousHigh={execution[^2].High:F6}";
            return false;
        }
        if (!emaStackAligned)
        {
            reason = $"RejectedEmaStackNotAligned Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, Ema5={quote?.Ema5:F6}, Ema9={quote?.Ema9:F6}, Ema21={quote?.Ema21:F6}";
            return false;
        }
        if (!recoveryVolumeConfirmed)
        {
            var averagePriorVolume = priorRecoveryVolumeCandles.Count == 3
                ? priorRecoveryVolumeCandles.Average(candle => (decimal)candle.Volume)
                : 0m;
            reason = $"RejectedWeakRecoveryVolume Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, RecoveryVolume={latest.Volume}, AveragePriorVolume={averagePriorVolume:F0}";
            return false;
        }

        var symbolKey = quote?.SymbolToken ?? quote?.TradingSymbol ?? "UNKNOWN";
        entryPrice = quote?.Ask > 0m ? quote.Ask : latest.Close;
        if (!TryMarkEntryForCandle(symbolKey, latest.Timestamp))
        {
            reason = $"DuplicateEntryForCandle Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}";
            return false;
        }

        reason = $"MultiframePullbackRecoveryLong Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, FifteenMinuteTrend=HHHL, FiveMinuteTrend=Intact, PullbackFiveMinuteLow={fiveMinuteLatest.Low:F6}, BullishRecovery=Confirmed, EntryPrice={entryPrice:F6}";
        return true;
    }

    private static bool HasHigherHighsAndHigherLows(IReadOnlyList<Candle> candles)
    {
        if (candles.Count < 6)
            return false;

        var split = candles.Count - 3;
        var older = candles.Take(split).ToList();
        var recent = candles.Skip(split).ToList();
        if (older.Count == 0)
            return false;

        var olderHigh = older.Max(c => c.High);
        var recentHigh = recent.Max(c => c.High);
        var olderLow = older.Min(c => c.Low);
        var recentLow = recent.Min(c => c.Low);

        return recentHigh > olderHigh && recentLow > olderLow;
    }

    private static List<Candle> AggregateCandles(IReadOnlyList<Candle> candles, TimeSpan interval)
    {
        return candles
            .GroupBy(candle => GetBucketStart(candle.Timestamp, interval))
            .Select(group =>
            {
                var ordered = group.OrderBy(candle => candle.Timestamp).ToList();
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
            .OrderBy(candle => candle.Timestamp)
            .ToList();
    }

    private static DateTime GetBucketStart(DateTime timestamp, TimeSpan interval)
    {
        var ticksPerInterval = interval.Ticks;
        var startTicks = timestamp.Ticks - (timestamp.Ticks % ticksPerInterval);
        return new DateTime(startTicks, timestamp.Kind);
    }

    private static bool TryGetVwapThreshold(
        TradingConfiguration configuration,
        decimal vwap,
        out decimal threshold,
        out string thresholdDescription)
    {
        threshold = 0m;
        thresholdDescription = "ThresholdMode=NotConfigured";

        if (configuration.EntryVwapProximityMode == VwapProximityMode.ABSOLUTE)
        {
            if (configuration.EntryVwapAbsoluteThreshold is not { } absoluteThreshold || absoluteThreshold <= 0m)
                return false;

            threshold = absoluteThreshold;
            thresholdDescription = "ThresholdMode=ABSOLUTE";
            return true;
        }

        if (configuration.EntryVwapProximityMode == VwapProximityMode.PERCENTAGE)
        {
            if (configuration.EntryVwapPercentThreshold is not { } percentThreshold || percentThreshold <= 0m || percentThreshold >= 100m || vwap <= 0m)
                return false;

            threshold = Math.Abs(vwap) * percentThreshold / 100m;
            thresholdDescription = $"ThresholdMode=PERCENTAGE, PercentThreshold={percentThreshold:F6}";
            return true;
        }

        return false;
    }

    public static bool TryGetRsiKeyZoneEntryReason(
        MarketQuoteData quote,
        IReadOnlyList<Candle> executionCandles,
        IReadOnlyList<Candle> fifteenMinuteCandles,
        IReadOnlyList<Candle> hourlyCandles,
        IReadOnlyList<Candle> dailyCandles,
        out decimal entryPrice,
        out string reason)
    {
        const int rsiPeriod = 14;
        var execution = NormalizeCandles(executionCandles);
        entryPrice = quote?.Ask > 0m
            ? quote.Ask
            : quote?.Ltp > 0m
                ? quote.Ltp
                : execution.Count > 0 ? execution[^1].Close : 0m;
        if (execution.Count < rsiPeriod + 2)
        {
            reason = $"RsiKeyZoneInsufficientExecutionCandles Required={rsiPeriod + 2}, Loaded={execution.Count}";
            return false;
        }

        var latest = execution[^1];
        var signalCloseTime = latest.Timestamp.AddMinutes(1);
        var daily = NormalizeCandles(dailyCandles)
            .Where(c => c.Timestamp.Date < latest.Timestamp.Date)
            .ToList();
        var hourly = NormalizeCandles(hourlyCandles)
            .Where(c => c.Timestamp.AddHours(1) <= signalCloseTime)
            .ToList();
        var fifteenMinute = NormalizeCandles(fifteenMinuteCandles)
            .Where(c => c.Timestamp.AddMinutes(15) <= signalCloseTime)
            .ToList();

        if (!TryGetLatestRsi(daily, rsiPeriod, out var dailyRsi, out _)
            || !TryGetLatestRsi(hourly, rsiPeriod, out var hourlyRsi, out _)
            || !TryGetLatestRsi(fifteenMinute, rsiPeriod, out var fifteenMinuteRsi, out _)
            || !TryGetLatestRsi(execution, rsiPeriod, out var executionRsi, out var previousExecutionRsi))
        {
            reason = $"RsiKeyZoneInsufficientHistory Daily={daily.Count}, Hourly={hourly.Count}, FifteenMinute={fifteenMinute.Count}, Execution={execution.Count}, Required={rsiPeriod + 2}";
            return false;
        }

        var higherTimeframesBullish = IsBullishRsiZone(dailyRsi) && IsBullishRsiZone(hourlyRsi);
        var fifteenMinutePullback = fifteenMinuteRsi >= 40m && fifteenMinuteRsi <= 45m;
        var executionConfirmed = latest.Close > latest.Open && executionRsi > previousExecutionRsi;
        if (!higherTimeframesBullish || !fifteenMinutePullback || !executionConfirmed)
        {
            reason = $"RsiKeyZoneNotSatisfied Timestamp={latest.Timestamp:O}, DailyRSI={dailyRsi:F2}, HourlyRSI={hourlyRsi:F2}, FifteenMinuteRSI={fifteenMinuteRsi:F2}, ExecutionRSIPrevious={previousExecutionRsi:F2}, ExecutionRSI={executionRsi:F2}, GreenCandle={latest.Close > latest.Open}";
            return false;
        }

        if (!TryMarkEntryForCandle(quote?.SymbolToken, latest.Timestamp))
        {
            reason = $"DuplicateEntryForCandle RsiKeyZone Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}";
            return false;
        }

        reason = $"RsiKeyZoneLongEntry Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, DailyRSI={dailyRsi:F2}, HourlyRSI={hourlyRsi:F2}, FifteenMinuteRSI={fifteenMinuteRsi:F2}, ExecutionRSIPrevious={previousExecutionRsi:F2}, ExecutionRSI={executionRsi:F2}, RsiPeriod={rsiPeriod}, RsiSource=Close";
        return true;
    }

    private static bool IsBullishRsiZone(decimal rsi) => rsi > 50m && rsi <= 80m;

    private static bool TryMarkEntryForCandle(string? symbolToken, DateTime timestamp) =>
        LastEnteredCandle.TryAdd($"{symbolToken}|{timestamp:O}", timestamp);

    private static List<Candle> NormalizeCandles(IEnumerable<Candle>? candles) => (candles ?? [])
        .Where(c => c != null && c.Open > 0m && c.High > 0m && c.Low > 0m && c.Close > 0m && c.High >= c.Low)
        .GroupBy(c => c.Timestamp)
        .Select(g => g.Last())
        .OrderBy(c => c.Timestamp)
        .ToList();

    private static bool TryGetLatestRsi(
        IReadOnlyList<Candle> candles,
        int period,
        out decimal latestRsi,
        out decimal previousRsi)
    {
        latestRsi = 0m;
        previousRsi = 0m;
        if (candles.Count < period + 2)
            return false;

        var averageGain = 0m;
        var averageLoss = 0m;
        for (var index = 1; index <= period; index++)
        {
            var change = candles[index].Close - candles[index - 1].Close;
            if (change > 0m) averageGain += change;
            else averageLoss -= change;
        }

        averageGain /= period;
        averageLoss /= period;
        var rsi = CalculateRsi(averageGain, averageLoss);
        previousRsi = rsi;

        for (var index = period + 1; index < candles.Count; index++)
        {
            var change = candles[index].Close - candles[index - 1].Close;
            var gain = Math.Max(change, 0m);
            var loss = Math.Max(-change, 0m);
            averageGain = ((averageGain * (period - 1)) + gain) / period;
            averageLoss = ((averageLoss * (period - 1)) + loss) / period;
            previousRsi = rsi;
            rsi = CalculateRsi(averageGain, averageLoss);
        }

        latestRsi = rsi;
        return true;
    }

    private static decimal CalculateRsi(decimal averageGain, decimal averageLoss)
    {
        if (averageLoss == 0m)
            return averageGain == 0m ? 50m : 100m;
        if (averageGain == 0m)
            return 0m;

        var relativeStrength = averageGain / averageLoss;
        return 100m - (100m / (1m + relativeStrength));
    }

    public static decimal CalculateSessionVwap(IReadOnlyList<Candle> candles, TimeSpan marketOpenTime)
    {
        if (candles == null || candles.Count == 0)
            return 0m;

        var sessionDate = candles[^1].Timestamp.Date;
        decimal notional = 0m;
        decimal volume = 0m;

        foreach (var candle in candles)
        {
            if (candle.Timestamp.Date != sessionDate || candle.Timestamp.TimeOfDay < marketOpenTime)
                continue;

            if (candle.Volume <= 0m)
                continue;

            var typicalPrice = (candle.High + candle.Low + candle.Close) / 3m;
            notional += typicalPrice * candle.Volume;
            volume += candle.Volume;
        }

        return volume > 0m ? notional / volume : 0m;
    }

}
