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

        entryPrice = quote?.Ltp ?? 0m;
        if (completed.Count < 10)
        {
            reason = $"InsufficientCandles: required=10, loaded={completed.Count}";
            return false;
        }

        var closes = completed.Select(c => c.Close).ToList();
        var ema5 = EmaCalculator.Calculate(closes, 5);
        var ema9 = EmaCalculator.Calculate(closes, 9);
        var previous = completed.Take(completed.Count - 1).Select(c => c.Close).ToList();
        var previousEma5 = EmaCalculator.Calculate(previous, 5);
        var previousEma9 = EmaCalculator.Calculate(previous, 9);

        var crossover = previousEma5 <= previousEma9 && ema5 > ema9;
        var pullback = EvaluatePullbackRecovery(completed, ema5, ema9);
        var eligible = crossover && pullback.Confirmed;
        reason = eligible
            ? $"BullishCrossover EMA5={ema5:F6}, EMA9={ema9:F6}, PreviousEMA5={previousEma5:F6}, PreviousEMA9={previousEma9:F6}; {pullback.FailureReason}"
            : $"WaitingForEMA5PullbackCrossover EMA5={ema5:F6}, EMA9={ema9:F6}, PreviousEMA5={previousEma5:F6}, PreviousEMA9={previousEma9:F6}; {(!crossover ? "EMA5 has not crossed above EMA9" : pullback.FailureReason)}";
        return eligible;
    }

    public static bool TryGetPullbackRecovery(
        IReadOnlyList<Candle> candles,
        out decimal pullbackLow,
        out decimal recoveryTrigger,
        out string reason)
    {
        var completed = (candles ?? [])
            .Where(c => c != null && c.Close > 0m && c.High > 0m && c.Low > 0m)
            .GroupBy(c => c.Timestamp)
            .Select(g => g.Last())
            .OrderBy(c => c.Timestamp)
            .ToList();

        pullbackLow = 0m;
        recoveryTrigger = 0m;
        if (completed.Count < 10)
        {
            reason = "at least ten completed candles and valid EMA5/EMA9 are required";
            return false;
        }

        var closes = completed.Select(c => c.Close).ToList();
        var result = EvaluatePullbackRecovery(completed, EmaCalculator.Calculate(closes, 5), EmaCalculator.Calculate(closes, 9));
        pullbackLow = result.PullbackLow;
        recoveryTrigger = result.RecoveryTriggerPrice;
        reason = result.FailureReason;
        return result.Confirmed;
    }

    private sealed record PullbackRecoveryEvidence(
        bool Confirmed,
        decimal PullbackLow,
        decimal RecoveryTriggerPrice,
        string FailureReason);

    private static PullbackRecoveryEvidence EvaluatePullbackRecovery(
        IReadOnlyList<Candle> candles,
        decimal ema5,
        decimal ema9)
    {
        if (candles.Count < 4 || ema5 <= 0m || ema9 <= 0m)
            return new(false, 0m, 0m, "at least four completed candles and valid EMA5/EMA9 are required");

        var recovery = candles[^1];
        var preceding = candles[^2];
        var trigger = preceding.High;
        var firstCandidateIndex = Math.Max(1, candles.Count - 4);
        Candle? pullback = null;

        for (var i = candles.Count - 2; i >= firstCandidateIndex; i--)
        {
            var candidate = candles[i];
            var prior = candles[i - 1];
            var nearEma5 = Math.Abs(candidate.Low - ema5) / ema5 * 100m <= 0.25m
                || (candidate.Low <= ema5 && candidate.Low >= ema9 * 0.9975m);
            var nearEma9 = Math.Abs(candidate.Low - ema9) / ema9 * 100m <= 0.25m;
            var isRetracement = candidate.Close < prior.Close
                || candidate.Low < prior.Low
                || candidate.Close < candidate.Open;
            var retracementPercent = prior.High > 0m
                ? (prior.High - candidate.Low) / prior.High * 100m
                : 0m;

            if ((nearEma5 || nearEma9) && isRetracement && retracementPercent >= 0.10m)
            {
                pullback = candidate;
                break;
            }
        }

        if (pullback == null)
            return new(false, 0m, trigger, "no meaningful pullback toward EMA5/EMA9 found in the preceding three completed candles");

        if (recovery.Close <= recovery.Open)
            return new(false, pullback.Low, trigger, "recovery candle did not close bullish");
        if (recovery.Close <= ema5)
            return new(false, pullback.Low, trigger, "recovery candle closed at or below EMA5");
        if (recovery.Close <= preceding.Close)
            return new(false, pullback.Low, trigger, "recovery candle did not close above the preceding close");
        if (recovery.Close <= trigger)
            return new(false, pullback.Low, trigger, $"recovery candle did not close above preceding candle high ({trigger:F2})");
        if (pullback.Close < ema9 * 0.9975m)
            return new(false, pullback.Low, trigger, "pullback closed materially below EMA9");

        return new(true, pullback.Low, trigger, "confirmed pullback followed by bullish close above preceding candle high");
    }
}
