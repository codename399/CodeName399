using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Configuration;
using CodeName399.Kite.API.Models.Enum;
using CodeName399.Kite.API.Models.Indicator;
using System.Collections.Concurrent;

namespace CodeName399.Kite.API.Application.Services;

/// <summary>Evaluates fresh EMA 9/21 bullish crossovers filtered by session VWAP proximity.</summary>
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

        if (execution.Count < 22)
        {
            reason = $"InsufficientExecutionCandles Required=22, Loaded={execution.Count}";
            return false;
        }

        var latest = execution[^1];
        var currentClosings = execution.Select(candle => candle.Close).ToList();
        var previousClosings = execution.Take(execution.Count - 1).Select(candle => candle.Close).ToList();

        var currentEma9 = Math.Round(EmaCalculator.Calculate(currentClosings, 9), 6, MidpointRounding.AwayFromZero);
        var currentEma21 = Math.Round(EmaCalculator.Calculate(currentClosings, 21), 6, MidpointRounding.AwayFromZero);
        var previousEma9 = Math.Round(EmaCalculator.Calculate(previousClosings, 9), 6, MidpointRounding.AwayFromZero);
        var previousEma21 = Math.Round(EmaCalculator.Calculate(previousClosings, 21), 6, MidpointRounding.AwayFromZero);

        var bullishCross = previousEma9 <= previousEma21 && currentEma9 > currentEma21;
        if (!bullishCross)
        {
            reason = $"WaitingForFreshBullishEmaCross Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9Previous={previousEma9:F6}, EMA21Previous={previousEma21:F6}, EMA9Current={currentEma9:F6}, EMA21Current={currentEma21:F6}, BullishCross=false";
            return false;
        }

        if (TryGetSidewaysRange(execution, configuration, out var sidewaysRangePercent, out var sidewaysLookback, out var sidewaysRangeLow, out var sidewaysRangeHigh))
        {
            reason = $"RejectedEntrySidewaysMarket Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9Previous={previousEma9:F6}, EMA21Previous={previousEma21:F6}, EMA9={currentEma9:F6}, EMA21={currentEma21:F6}, BullishCross=true, SidewaysLookback={sidewaysLookback}, SidewaysRangePercent={sidewaysRangePercent:F6}, SidewaysRangeLow={sidewaysRangeLow:F6}, SidewaysRangeHigh={sidewaysRangeHigh:F6}, ConfiguredSidewaysRangePercent={configuration.EntrySidewaysRangePercent:F6}";
            return false;
        }

        var sessionVwap = CalculateSessionVwap(execution, configuration.MarketOpenTime);
        if (sessionVwap <= 0m)
        {
            reason = $"RejectedInvalidSessionVwap Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={currentEma9:F6}, EMA21={currentEma21:F6}, VWAP={sessionVwap:F6}, BullishCross=true";
            return false;
        }

        if (!TryGetVwapThreshold(configuration, sessionVwap, out var threshold, out var thresholdDescription))
        {
            reason = $"RejectedVwapThresholdNotConfigured Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={currentEma9:F6}, EMA21={currentEma21:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={(latest.Close - sessionVwap):F6}, AbsoluteVwapDistance={Math.Abs(latest.Close - sessionVwap):F6}, ThresholdMode=NotConfigured, BullishCross=true";
            return false;
        }

        var signedVwapDistance = latest.Close - sessionVwap;
        var vwapDistance = Math.Abs(signedVwapDistance);
        if (vwapDistance > threshold)
        {
            reason = $"RejectedEntryExtendedFromVwap Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={currentEma9:F6}, EMA21={currentEma21:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={signedVwapDistance:F6}, AbsoluteVwapDistance={vwapDistance:F6}, ConfiguredThreshold={threshold:F6}, {thresholdDescription}, BullishCross=true, EntryRejectedExtendedFromVwap=true";
            return false;
        }

        var symbolKey = quote?.SymbolToken ?? quote?.TradingSymbol ?? "UNKNOWN";
        entryPrice = quote?.Ask > 0m ? quote.Ask : latest.Close;
        if (!TryMarkEntryForCandle(symbolKey, latest.Timestamp))
        {
            reason = $"DuplicateEntryForCandle Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={currentEma9:F6}, EMA21={currentEma21:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={signedVwapDistance:F6}, AbsoluteVwapDistance={vwapDistance:F6}, ConfiguredThreshold={threshold:F6}, {thresholdDescription}";
            return false;
        }

        reason = $"Ema921VwapProximityLong Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9Previous={previousEma9:F6}, EMA21Previous={previousEma21:F6}, EMA9={currentEma9:F6}, EMA21={currentEma21:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={signedVwapDistance:F6}, AbsoluteVwapDistance={vwapDistance:F6}, ConfiguredThreshold={threshold:F6}, {thresholdDescription}, BullishCross=true, EntryPrice={entryPrice:F6}";
        return true;
    }

    private static bool TryGetSidewaysRange(
        IReadOnlyList<Candle> execution,
        TradingConfiguration configuration,
        out decimal rangePercent,
        out int lookback,
        out decimal rangeLow,
        out decimal rangeHigh)
    {
        rangePercent = 0m;
        lookback = Math.Max(2, configuration.EntrySidewaysLookbackCandles);
        rangeLow = 0m;
        rangeHigh = 0m;

        if (configuration.EntrySidewaysRangePercent <= 0m || configuration.EntrySidewaysRangePercent >= 100m)
            return false;

        var candles = execution
            .TakeLast(Math.Min(lookback, execution.Count))
            .ToList();
        if (candles.Count < 2)
            return false;

        rangeLow = candles.Min(candle => candle.Low);
        rangeHigh = candles.Max(candle => candle.High);
        if (rangeLow <= 0m)
            return false;

        rangePercent = ((rangeHigh - rangeLow) / rangeLow) * 100m;
        return rangePercent <= configuration.EntrySidewaysRangePercent;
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
