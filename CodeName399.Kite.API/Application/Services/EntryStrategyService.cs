using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Configuration;
using CodeName399.Kite.API.Models.Enum;
using CodeName399.Kite.API.Models.Indicator;
using System.Collections.Concurrent;

namespace CodeName399.Kite.API.Application.Services;

/// <summary>Evaluates the 9 EMA / 21 EMA crossover, pullback and breakout entry route.</summary>
public static class EntryStrategyService
{
    private const int MinimumCompletedCandles = 22;
    private static readonly ConcurrentDictionary<string, PullbackSetup> ActivePullbackSetups = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, DateTime> LastEnteredCandle = new(StringComparer.OrdinalIgnoreCase);

    public static bool TryGetEntryReason(
        MarketQuoteData quote,
        List<Candle> candles,
        TradingConfiguration configuration,
        out decimal entryPrice,
        out string reason)
    {
        var completed = (candles ?? [])
            .Where(c => c != null && c.Close > 0m && c.High > 0m && c.Low > 0m)
            .GroupBy(c => c.Timestamp)
            .Select(g => g.Last())
            .OrderBy(c => c.Timestamp)
            .ToList();

        entryPrice = completed.Count > 0 ? completed[^1].Close : quote?.Ltp ?? 0m;

        if (completed.Count < MinimumCompletedCandles)
        {
            reason = $"InsufficientCandlesForEMA9EMA21: required={MinimumCompletedCandles}, loaded={completed.Count}";
            return false;
        }

        var latest = completed[^1];
        var closingPrices = completed.Select(c => c.Close).ToList();
        var previousClosingPrices = completed.Take(completed.Count - 1).Select(c => c.Close).ToList();

        var ema9Latest = EmaCalculator.Calculate(closingPrices, 9);
        var ema21Latest = EmaCalculator.Calculate(closingPrices, 21);
        var ema9Previous = EmaCalculator.Calculate(previousClosingPrices, 9);
        var ema21Previous = EmaCalculator.Calculate(previousClosingPrices, 21);

        if (ema9Latest <= 0m || ema21Latest <= 0m || ema9Previous <= 0m || ema21Previous <= 0m)
        {
            reason = "InvalidEMA9EMA21Values";
            return false;
        }

        var bullishCross = ema9Previous <= ema21Previous && ema9Latest > ema21Latest;
        var symbolKey = quote?.SymbolToken ?? quote?.TradingSymbol ?? "UNKNOWN";
        if (bullishCross)
        {
            ActivePullbackSetups[symbolKey] = new PullbackSetup
            {
                CrossoverTimestamp = latest.Timestamp,
                PullbackHigh = latest.High,
                PullbackLow = latest.Low,
                PullbackCandles = 0,
                Complete = false,
                LastTimestamp = latest.Timestamp
            };
            reason = $"BullishEmaCrossoverStartedPullback Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}";
            return false;
        }

        if (!ActivePullbackSetups.TryGetValue(symbolKey, out var setup))
        {
            reason = $"WaitingForBullishEmaCrossover Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, PreviousEMA9={ema9Previous:F6}, PreviousEMA21={ema21Previous:F6}";
            return false;
        }

        if (latest.Timestamp <= setup.CrossoverTimestamp)
        {
            reason = $"WaitingForPostCrossoverCandles Timestamp={latest.Timestamp:O}, CrossoverTimestamp={setup.CrossoverTimestamp:O}";
            return false;
        }

        if (ema9Latest <= ema21Latest)
        {
            ActivePullbackSetups.TryRemove(symbolKey, out _);
            reason = $"RejectedPullbackBecauseEMA9CrossedBelowEMA21 Timestamp={latest.Timestamp:O}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}";
            return false;
        }

        if (!setup.Complete)
        {
            setup.PullbackCandles++;
            setup.PullbackHigh = Math.Max(setup.PullbackHigh, latest.High);
            setup.PullbackLow = Math.Min(setup.PullbackLow, latest.Low);
            setup.LastTimestamp = latest.Timestamp;

            const int maxPullbackCandles = 20;
            if (setup.PullbackCandles >= 2)
                setup.Complete = true;

            if (setup.PullbackCandles >= maxPullbackCandles)
            {
                ActivePullbackSetups.TryRemove(symbolKey, out _);
                reason = $"RejectedPullbackExpired Timestamp={latest.Timestamp:O}, PullbackCandles={setup.PullbackCandles}, MaxPullbackCandles={maxPullbackCandles}";
                return false;
            }

            if (!setup.Complete)
            {
                reason = $"PullbackForming Timestamp={latest.Timestamp:O}, PullbackCandles={setup.PullbackCandles}, PullbackHigh={setup.PullbackHigh:F6}, PullbackLow={setup.PullbackLow:F6}";
                return false;
            }
        }

        if (setup.Complete && latest.Low < setup.PullbackLow)
        {
            ActivePullbackSetups.TryRemove(symbolKey, out _);
            reason = $"RejectedPriceBelowPullbackLow Timestamp={latest.Timestamp:O}, CandleLow={latest.Low:F6}, PullbackLow={setup.PullbackLow:F6}";
            return false;
        }

        if (latest.Close <= setup.PullbackHigh)
        {
            reason = $"WaitingForCompletedCandleCloseAbovePullbackHigh Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, PullbackHigh={setup.PullbackHigh:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}";
            return false;
        }

        if (latest.Close <= ema21Latest)
        {
            reason = $"RejectedBreakoutBelowEMA21 Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA21={ema21Latest:F6}";
            return false;
        }

        entryPrice = quote?.Ask > 0m ? quote.Ask : latest.Close;
        if (!TryMarkEntryForCandle(symbolKey, latest.Timestamp))
        {
            reason = $"DuplicateEntryForCandle Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}";
            return false;
        }

        ActivePullbackSetups.TryRemove(symbolKey, out _);
        reason = $"Ema921PullbackBreakoutLong Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, PullbackHigh={setup.PullbackHigh:F6}, PullbackLow={setup.PullbackLow:F6}, EntryPrice={entryPrice:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}";
        return true;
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

    private sealed class PullbackSetup
    {
        public DateTime CrossoverTimestamp { get; init; }
        public decimal PullbackHigh { get; set; }
        public decimal PullbackLow { get; set; }
        public int PullbackCandles { get; set; }
        public bool Complete { get; set; }
        public DateTime LastTimestamp { get; set; }
    }
}
