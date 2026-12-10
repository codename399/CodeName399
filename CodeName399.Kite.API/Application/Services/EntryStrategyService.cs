using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Indicator;

namespace CodeName399.Kite.API.Application.Services;

/// <summary>Entry occurs on a completed-candle bullish EMA9/EMA21 crossover.</summary>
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

        entryPrice = quote?.Ltp ?? 0m;
        if (completed.Count < 22)
        {
            reason = $"InsufficientCandles: required=22, loaded={completed.Count}";
            return false;
        }

        var closes = completed.Select(c => c.Close).ToList();
        var ema9 = EmaCalculator.Calculate(closes, 9);
        var ema21 = EmaCalculator.Calculate(closes, 21);
        var previous = completed.Take(completed.Count - 1).Select(c => c.Close).ToList();
        var previousEma9 = EmaCalculator.Calculate(previous, 9);
        var previousEma21 = EmaCalculator.Calculate(previous, 21);

        var eligible = previousEma9 <= previousEma21 && ema9 > ema21;
        reason = eligible
            ? $"BullishCrossover EMA9={ema9:F6}, EMA21={ema21:F6}, PreviousEMA9={previousEma9:F6}, PreviousEMA21={previousEma21:F6}"
            : $"WaitingForBullishCrossover EMA9={ema9:F6}, EMA21={ema21:F6}, PreviousEMA9={previousEma9:F6}, PreviousEMA21={previousEma21:F6}";
        return eligible;
    }
}
