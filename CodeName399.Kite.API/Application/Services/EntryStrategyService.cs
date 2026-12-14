using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Indicator;

namespace CodeName399.Kite.API.Application.Services;

/// <summary>Entry occurs on a completed-candle bullish EMA5/EMA9 crossover.</summary>
public static class EntryStrategyService
{
    public static bool TryGetEntryReason(MarketQuoteData quote, List<Candle> candles, out decimal entryPrice, out string reason)
    {
        var completed = (candles ?? [])
            .Where(c => c != null && c.Close > 0m && c.High > 0m && c.Low > 0m)
            .GroupBy(c => c.Timestamp)
            .Select(g => g.Last())
            .OrderBy(c => c.Timestamp)
            .ToList();

        entryPrice = completed.Count > 0 ? completed[^1].Close : quote?.Ltp ?? 0m;
        if (completed.Count < 11)
        {
            reason = $"InsufficientCandles: required=11, loaded={completed.Count}";
            return false;
        }

        var ema5Series1m = EmaCalculator.CalculateSeries(completed.Select(c => c.Close).ToList(), 5);
        var ema9Series1m = EmaCalculator.CalculateSeries(completed.Select(c => c.Close).ToList(), 9);
        if (ema5Series1m.Count != completed.Count || ema9Series1m.Count != completed.Count)
        {
            reason = "InvalidEMA1mSeries";
            return false;
        }

        var ema5_1m = ema5Series1m[^1];
        var ema9_1m = ema9Series1m[^1];
        var previousEma5_1m = ema5Series1m[^2];
        var previousEma9_1m = ema9Series1m[^2];
        if (ema5_1m <= 0m || ema9_1m <= 0m)
        {
            reason = "InvalidEMA1mValues";
            return false;
        }

        var crossover = previousEma5_1m <= previousEma9_1m && ema5_1m > ema9_1m;
        if (!crossover)
        {
            reason = $"WaitingForFreshBullishCrossover EMA5={ema5_1m:F6}, EMA9={ema9_1m:F6}, PreviousEMA5={previousEma5_1m:F6}, PreviousEMA9={previousEma9_1m:F6}";
            return false;
        }

        var candles5m = AggregateCompletedCandles(completed, TimeSpan.FromMinutes(5));
        var candles15m = AggregateCompletedCandles(completed, TimeSpan.FromMinutes(15));
        if (candles5m.Count < 2 || candles15m.Count < 2)
        {
            reason = $"InsufficientHigherTimeframeCandles 5m={candles5m.Count}, 15m={candles15m.Count}";
            return false;
        }

        var ema5Series5m = EmaCalculator.CalculateSeries(candles5m.Select(c => c.Close).ToList(), 5);
        var ema9Series5m = EmaCalculator.CalculateSeries(candles5m.Select(c => c.Close).ToList(), 9);
        var ema5Series15m = EmaCalculator.CalculateSeries(candles15m.Select(c => c.Close).ToList(), 5);
        var ema9Series15m = EmaCalculator.CalculateSeries(candles15m.Select(c => c.Close).ToList(), 9);

        var bullish15m = ema5Series15m[^1] > ema9Series15m[^1];
        var bullish5m = ema5Series5m[^1] > ema9Series5m[^1];
        var rising5m = ema5Series5m[^1] > ema5Series5m[^2] && ema9Series5m[^1] > ema9Series5m[^2];
        if (!bullish15m)
        {
            reason = "15mTrendNotBullish";
            return false;
        }
        if (!bullish5m)
        {
            reason = "5mTrendNotBullish";
            return false;
        }
        if (!rising5m)
        {
            reason = "5mEMAsNotRising";
            return false;
        }

        var justClosed = completed[^1];
        if (justClosed.Close <= ema5_1m || justClosed.Close <= ema9_1m)
        {
            reason = $"CandleCloseNotAboveEMAs Close={justClosed.Close:F6}, EMA5={ema5_1m:F6}, EMA9={ema9_1m:F6}";
            return false;
        }

        var previous10Volumes = completed.Skip(completed.Count - 11).Take(10).Select(c => c.Volume).ToList();
        if (previous10Volumes.Any(v => v <= 0m) || justClosed.Volume <= 0m)
        {
            reason = "VolumeMissingOrInvalid";
            return false;
        }

        var averageVolume10 = previous10Volumes.Sum() / 10m;
        if (justClosed.Volume <= averageVolume10)
        {
            reason = $"VolumeNotConfirmed Current={justClosed.Volume:F0}, Average10={averageVolume10:F0}";
            return false;
        }

        var gapPercent = ema9_1m == 0m ? 0m : (ema5_1m - ema9_1m) / ema9_1m * 100m;
        reason = $"BullishCrossoverAtClose EMA5={ema5_1m:F6}, EMA9={ema9_1m:F6}, GapPercent={gapPercent:F4}, Volume={justClosed.Volume:F0}, AverageVolume10={averageVolume10:F0}, 5mSlope=Rising, 15mBullish=True";
        return true;
    }

    private static List<Candle> AggregateCompletedCandles(IReadOnlyList<Candle> completed1m, TimeSpan timeframe)
    {
        if (completed1m.Count == 0)
            return [];

        var latestClose = completed1m[^1].Timestamp.AddMinutes(1);
        return completed1m
            .GroupBy(c => FloorToExchangeBoundary(c.Timestamp, timeframe))
            .Where(g => g.Count() == (int)timeframe.TotalMinutes)
            .Select(g =>
            {
                var ordered = g.OrderBy(c => c.Timestamp).ToList();
                return new Candle
                {
                    Timestamp = g.Key,
                    Open = ordered[0].Open,
                    High = ordered.Max(c => c.High),
                    Low = ordered.Min(c => c.Low),
                    Close = ordered[^1].Close,
                    Volume = ordered.Sum(c => c.Volume)
                };
            })
            .Where(c => c.Timestamp.Add(timeframe) <= latestClose)
            .OrderBy(c => c.Timestamp)
            .ToList();
    }

    private static DateTime FloorToExchangeBoundary(DateTime timestamp, TimeSpan timeframe)
    {
        var intervalMinutes = (int)timeframe.TotalMinutes;
        return timestamp.Date
            .AddHours(timestamp.Hour)
            .AddMinutes(timestamp.Minute - (timestamp.Minute % intervalMinutes));
    }

}
