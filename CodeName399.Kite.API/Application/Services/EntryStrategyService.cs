using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Indicator;

namespace CodeName399.Kite.API.Application.Services;

/// <summary>Entry occurs at a completed candle close when a bullish EMA9/EMA21 crossover occurs.</summary>
public static class EntryStrategyService
{
    private const int MinimumCompletedCandles = 22;

    public static bool TryGetEntryReason(MarketQuoteData quote, List<Candle> candles, out decimal entryPrice, out string reason)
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

        var closingPrices = completed.Select(c => c.Close).ToList();
        var previousClosingPrices = completed
            .Take(completed.Count - 1)
            .Select(c => c.Close)
            .ToList();

        var ema9Latest = EmaCalculator.Calculate(closingPrices, 9);
        var ema21Latest = EmaCalculator.Calculate(closingPrices, 21);
        var ema9Previous = EmaCalculator.Calculate(previousClosingPrices, 9);
        var ema21Previous = EmaCalculator.Calculate(previousClosingPrices, 21);

        if (ema9Latest <= 0m || ema21Latest <= 0m || ema9Previous <= 0m || ema21Previous <= 0m)
        {
            reason = "InvalidEMA9EMA21Values";
            return false;
        }

        var ema9CrossedAboveEma21 = ema9Previous <= ema21Previous
            && ema9Latest > ema21Latest;

        if (!ema9CrossedAboveEma21)
        {
            reason = $"WaitingForBullishEmaCrossover EMA9={ema9Latest:F6}, EMA21={ema21Latest:F6}, PreviousEMA9={ema9Previous:F6}, PreviousEMA21={ema21Previous:F6}";
            return false;
        }

        reason = "EMA9CrossedAboveEMA21AtClose";
        return true;
    }
}
