using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Configuration;
using CodeName399.Kite.API.Models.Enum;
using CodeName399.Kite.API.Models.Indicator;
using System.Collections.Concurrent;

namespace CodeName399.Kite.API.Application.Services;

/// <summary>Completed-candle bullish EMA9/EMA21 crossover with an intraday VWAP proximity gate.</summary>
public static class EntryStrategyService
{
    private const int MinimumCompletedCandles = 22;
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
        if (!bullishCross)
        {
            reason = $"WaitingForBullishEmaCrossover Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, PreviousEMA9={ema9Previous:F6}, PreviousEMA21={ema21Previous:F6}";
            return false;
        }

        var sessionVwap = CalculateSessionVwap(completed, configuration.MarketOpenTime);
        if (sessionVwap <= 0m)
        {
            reason = $"InvalidSessionVWAP Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, VWAP=0";
            return false;
        }

        var signedVwapDistance = latest.Close - sessionVwap;
        var absoluteVwapDistance = Math.Abs(signedVwapDistance);
        var mode = configuration.EntryVwapProximityMode;

        decimal configuredThreshold;
        if (mode == VwapProximityMode.ABSOLUTE)
        {
            if (configuration.EntryVwapAbsoluteThreshold is null || configuration.EntryVwapAbsoluteThreshold <= 0m)
            {
                reason = $"VWAPThresholdNotConfigured Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={signedVwapDistance:F6}, AbsoluteVwapDistance={absoluteVwapDistance:F6}, Mode={mode}";
                return false;
            }
            configuredThreshold = configuration.EntryVwapAbsoluteThreshold.Value;
        }
        else if (mode == VwapProximityMode.PERCENTAGE)
        {
            if (configuration.EntryVwapPercentThreshold is null || configuration.EntryVwapPercentThreshold <= 0m)
            {
                reason = $"VWAPThresholdNotConfigured Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={signedVwapDistance:F6}, AbsoluteVwapDistance={absoluteVwapDistance:F6}, Mode={mode}";
                return false;
            }
            configuredThreshold = sessionVwap * configuration.EntryVwapPercentThreshold.Value / 100m;
        }
        else
        {
            reason = $"VWAPThresholdNotConfigured Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={signedVwapDistance:F6}, AbsoluteVwapDistance={absoluteVwapDistance:F6}, Mode={mode}";
            return false;
        }

        if (absoluteVwapDistance > configuredThreshold)
        {
            reason = $"RejectedEntryExtendedFromVWAP Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={signedVwapDistance:F6}, AbsoluteVwapDistance={absoluteVwapDistance:F6}, ConfiguredThreshold={configuredThreshold:F6}, Mode={mode}";
            return false;
        }

        var duplicateKey = $"{quote?.SymbolToken}|{latest.Timestamp:O}";
        if (!LastEnteredCandle.TryAdd(duplicateKey, latest.Timestamp))
        {
            reason = $"DuplicateEntryForCandle Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={signedVwapDistance:F6}, AbsoluteVwapDistance={absoluteVwapDistance:F6}, ConfiguredThreshold={configuredThreshold:F6}, Mode={mode}";
            return false;
        }

        reason = $"EMA9CrossedAboveEMA21AtCloseNearVWAP Timestamp={latest.Timestamp:O}, Close={latest.Close:F6}, EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, VWAP={sessionVwap:F6}, SignedVwapDistance={signedVwapDistance:F6}, AbsoluteVwapDistance={absoluteVwapDistance:F6}, ConfiguredThreshold={configuredThreshold:F6}, Mode={mode}";
        return true;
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
