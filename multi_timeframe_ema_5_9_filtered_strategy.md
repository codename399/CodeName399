# Multi-Timeframe EMA 5/9 Strategy — Filtered Entry Approach

## 1. Objective

Use EMA 5/9 crossovers across 15-minute, 5-minute, and 1-minute candles to identify aligned intraday momentum while filtering some weak signals.

**Entry timing is strict:** Enter after the close of the 1-minute candle on which the fresh bullish EMA 5/9 crossover is confirmed. Do not wait for a pullback, recovery, retest, or a later candle.

This approach can reduce some false signals; it cannot eliminate them completely.

## 2. Timeframe roles

| Timeframe | Purpose | Conditions |
|---|---|---|
| 15-minute | Trend direction | Latest completed candle: EMA 5 > EMA 9 |
| 5-minute | Trend and momentum confirmation | Latest completed candle: EMA 5 > EMA 9; EMA 5 and EMA 9 both rising |
| 1-minute | Entry trigger | Fresh bullish EMA 5/9 crossover; close above both EMAs; volume confirmation |

Use only completed candles for confirmation. Never use an unfinished 5-minute or 15-minute candle.

## 3. Indicator calculations

Calculate EMA 5 and EMA 9 independently for each timeframe using candle close prices.

For EMA period `N`:

- `Multiplier = 2 / (N + 1)`
- `EMA = (Close × Multiplier) + (Previous EMA × (1 - Multiplier))`

Use a consistent initialization method and sufficient historical candles for warm-up. Use unrounded values for crossover detection; round only for display/logging if needed.

### EMA slope

For the 5-minute timeframe, require both EMAs to be rising:

- `EMA5_5m_Current > EMA5_5m_Previous`
- `EMA9_5m_Current > EMA9_5m_Previous`

Both values must refer to consecutive completed 5-minute candles.

### EMA separation

Calculate the 1-minute EMA separation:

`GapPercent = ((EMA5_1m - EMA9_1m) / EMA9_1m) × 100`

For a bullish crossover, the gap is positive after the crossover. If a minimum gap is used, define it as a configurable parameter and determine its value through out-of-sample backtesting. Do not assume a universal threshold.

**Important timing note:** A minimum positive gap can cause the strategy to miss the exact crossover candle if the gap is too small at that close. If the requirement is to enter on the crossover candle itself, use the gap as a logged research metric initially, not as a mandatory entry filter. A later-candle gap confirmation would violate the immediate-entry rule.

## 4. Long entry conditions

Evaluate entry once, immediately after each new 1-minute candle is finalized.

All mandatory conditions must be true:

1. Latest completed 15-minute candle has `EMA5_15m > EMA9_15m`.
2. Latest completed 5-minute candle has `EMA5_5m > EMA9_5m`.
3. Both 5-minute EMAs are rising versus the preceding completed 5-minute candle.
4. Previous completed 1-minute candle has `EMA5_1m <= EMA9_1m`.
5. Just-closed 1-minute candle has `EMA5_1m > EMA9_1m`.
6. Just-closed 1-minute candle closes above both `EMA5_1m` and `EMA9_1m`.
7. Just-closed 1-minute candle volume is greater than the average volume of the preceding 10 completed 1-minute candles.
8. No open position or pending entry order exists for the instrument.
9. Market data is valid and fresh, and all configured risk, funds, market-hours, and order checks pass.

Conditions 4 and 5 define the fresh bullish crossover. Submit the entry after that candle closes. **Do not wait for a pullback, recovery, retest, or subsequent candle.**

### Volume calculation

`AverageVolume10 = Sum(Volume of the preceding 10 completed 1m candles) / 10`

`VolumeConfirmed = CurrentClosed1mVolume > AverageVolume10`

Use the preceding 10 candles only; do not include the crossover candle in the average. If volume is missing, zero, stale, or unreliable, do not silently treat it as confirmed. Apply a documented missing-volume policy (recommended: reject the signal and log the reason).

Volume is market-data-provider dependent. Validate that the feed's volume field represents comparable per-candle volume before relying on this filter.

### Entry execution

- Detect the crossover only after the 1-minute candle is finalized.
- Submit the buy order immediately after processing the candle-close event.
- Record the signal candle close, order submission time, and actual average fill price.
- A market order submitted after candle close may fill at a different price due to latency, spread, and slippage.
- Do not assume a backtest fill at the candle close unless the execution model can realistically support it. Include slippage and all transaction charges.

## 5. EMA separation: research filter, not an initial hard gate

Log the 1-minute `GapPercent` for every candidate crossover. Analyze results by gap ranges to determine whether a minimum separation improves net performance.

Initially, do not require a later candle to widen the gap, because that delays entry and conflicts with the immediate-crossover entry requirement. If testing a minimum gap on the crossover candle, ensure it is evaluated using only that candle's finalized EMA values and compare the missed-trade impact.

Avoid division by zero and invalid EMA values.

## 6. Exit conditions

Exit a position when either condition occurs:

1. **EMA exit:** A completed 1-minute candle confirms a bearish crossover:
   - Previous completed candle: `EMA5_1m >= EMA9_1m`
   - Just-closed candle: `EMA5_1m < EMA9_1m`
2. **Protective stop-loss:** The configured stop-loss is hit. It must remain active regardless of EMA state.

Do not delay a protective stop-loss while waiting for an EMA crossover. Define stop distance, risk per trade, maximum daily loss, and maximum open positions in configuration before live deployment.

## 7. Signal rejection and duplicate prevention

Reject or skip an entry when:

- The latest completed 15-minute or 5-minute trend filter is not bullish.
- Either 5-minute EMA is not rising.
- There is no fresh 1-minute bullish crossover.
- The crossover candle does not close above both 1-minute EMAs.
- Volume confirmation fails or volume data is invalid under the selected policy.
- The candle is incomplete, duplicated, out of sequence, or market data is stale.
- An open position or pending entry order already exists.
- Risk, funds, market-hours, or configured trading limits fail.

Do not buy repeatedly while EMA 5 remains above EMA 9. A new entry requires a new crossover event after the previous signal has reset.

## 8. Candle synchronization and data quality

Build 1-minute candles from the tick stream and derive 5-minute and 15-minute candles from the same 1-minute candle series, or use one consistent source for all timeframes.

Use exchange-time boundaries in `Asia/Kolkata`:

- 1-minute candle: each minute.
- 5-minute candle: minute boundaries divisible by 5.
- 15-minute candle: minute boundaries divisible by 15.

Finalize higher-timeframe candles only after all constituent 1-minute candles are complete. If a constituent candle is missing, mark the higher-timeframe candle incomplete and do not use it for confirmation until repaired or handled by the documented missing-data policy.

When a 1-minute candle closes at a shared 5-minute or 15-minute boundary:

1. Finalize the 1-minute candle.
2. Finalize any 5-minute and 15-minute candles whose boundaries have been reached.
3. Update all affected EMA states and volume history.
4. Evaluate the 1-minute entry using the latest completed higher-timeframe states.
5. Process the signal exactly once.

Use the same ordering in live trading and backtesting to avoid look-ahead bias.

## 9. C# implementation outline

Suggested per-instrument state (adapt to the application's existing models and decimal/time conventions):

```csharp
public sealed class MultiTimeframeEmaState
{
    public decimal Ema5_1m { get; set; }
    public decimal Ema9_1m { get; set; }
    public decimal PreviousEma5_1m { get; set; }
    public decimal PreviousEma9_1m { get; set; }

    public decimal Ema5_5m { get; set; }
    public decimal Ema9_5m { get; set; }
    public decimal PreviousEma5_5m { get; set; }
    public decimal PreviousEma9_5m { get; set; }

    public decimal Ema5_15m { get; set; }
    public decimal Ema9_15m { get; set; }

    public DateTime LastProcessed1mClose { get; set; }
    public bool HasOpenPosition { get; set; }
}
```

Illustrative predicate:

```csharp
bool bullish15m =
    state.Ema5_15m > state.Ema9_15m;

bool bullish5m =
    state.Ema5_5m > state.Ema9_5m;

bool rising5m =
    state.Ema5_5m > state.PreviousEma5_5m &&
    state.Ema9_5m > state.PreviousEma9_5m;

bool crossedUp1m =
    state.PreviousEma5_1m <= state.PreviousEma9_1m &&
    state.Ema5_1m > state.Ema9_1m;

bool candleAboveEmas =
    closed1m.Close > state.Ema5_1m &&
    closed1m.Close > state.Ema9_1m;

decimal averageVolume10 = previous10Closed1mCandles.Average(x => x.Volume);
bool volumeConfirmed = closed1m.Volume > averageVolume10;

bool canEnter =
    bullish15m &&
    bullish5m &&
    rising5m &&
    crossedUp1m &&
    candleAboveEmas &&
    volumeConfirmed &&
    !state.HasOpenPosition &&
    !hasPendingEntryOrder &&
    riskChecksPassed &&
    marketDataIsValid;
```

The sample assumes the `Previous...` properties refer to the immediately preceding completed candle for that timeframe. Ensure the previous 10 volume candles exclude the current crossover candle. Add warm-up, missing-data, divide-by-zero, and stale-data checks before evaluating the predicate.

Process each finalized 1-minute candle exactly once. Track the last processed candle timestamp and persist or reconstruct it safely after reconnects and service restarts.

## 10. Backtesting plan

Compare these versions using identical instruments, dates, risk rules, and realistic execution assumptions:

1. Basic multi-timeframe EMA 5/9.
2. EMA 5/9 plus 5-minute slope confirmation.
3. EMA 5/9 plus slope and 1-minute volume confirmation.
4. The above plus an optional minimum EMA separation filter evaluated on the crossover candle.

Measure:

- Number of trades.
- Win rate.
- Gross and net profit after brokerage, taxes, fees, and slippage.
- Average profit and loss per trade.
- Profit factor.
- Maximum drawdown.
- False-signal rate, with a defined label (for example, trades stopped out within a specified number of candles).
- Missed opportunities due to higher-timeframe, slope, or volume filters.
- Entry slippage between signal candle close and modeled fill.
- Results across trending, sideways, volatile, and low-volume sessions.

Use out-of-sample dates or walk-forward testing. Do not choose thresholds and report performance on the same data without a separate validation set.

## 11. Limitations and operational safeguards

- No EMA or volume filter can eliminate false signals.
- EMA crossovers lag price and can whipsaw in sideways markets.
- Higher-timeframe confirmation can filter countertrend signals but can also miss early moves.
- Volume quality varies by provider and must be validated.
- A market order after candle close is not guaranteed to fill at the candle's close.
- Missing ticks or candles can distort EMA and volume calculations.
- Never use unfinished higher-timeframe candles in a backtest or live decision.
- Paper-trade and validate feed quality, order handling, latency, charges, and slippage before considering live deployment.

## 12. Final rule summary

**BUY:** At the close of the 1-minute candle that produces a fresh EMA 5 crossover above EMA 9, only if the latest completed 5-minute and 15-minute candles are bullish, both 5-minute EMAs are rising, the 1-minute candle closes above both EMAs, volume is above the average of the previous 10 completed 1-minute candles, and all risk/data/order checks pass.

**Do not wait for:** Pullback, recovery, retest, or a later candle.

**EMA separation:** Log and backtest it first; do not require a later candle's gap expansion because that would delay entry.

**EXIT:** On a confirmed 1-minute EMA 5/9 bearish crossover, or immediately when the protective stop-loss is hit.

**Signal processing:** One evaluation per finalized 1-minute candle, with duplicate-event protection.
