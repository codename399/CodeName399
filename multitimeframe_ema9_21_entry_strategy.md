# Multi-Timeframe EMA 9/21 Crossover --- Equity Long Entry Strategy

## 1. Purpose

This document defines a rule-based **long-only intraday entry strategy**
using EMA 9 and EMA 21 across three timeframes:

-   **15-minute:** primary trend filter
-   **5-minute:** trend confirmation
-   **1-minute:** entry trigger

The strategy is intended for liquid NSE equity instruments. It does not
guarantee profitable trades. Validate it with historical data and paper
trading before enabling live orders.

## 2. Indicators and candle requirements

Calculate the following independently for each timeframe:

-   EMA 9
-   EMA 21

Use the close price of candles for EMA calculations.

### Important calculation rules

1.  Build or obtain separate 1-minute, 5-minute, and 15-minute OHLC
    candles.
2.  Calculate each timeframe's EMA from that timeframe's own
    candle-close series.
3.  Do **not** calculate a 15-minute EMA by aggregating or averaging
    1-minute EMA values.
4.  Use completed candles for all signals. An unfinished
    higher-timeframe candle can change its EMA relationship before it
    closes.
5.  Keep sufficient historical candles to warm up the EMA calculations
    before evaluating signals.
6.  Use consistent EMA initialization and precision across backtesting
    and live trading. Keep full internal precision; round only for
    display or exchange tick-size requirements.

EMA formula:

\[ EMA_t = Close_t `\times `{=tex}`\alpha `{=tex}+ EMA\_{t-1}
`\times `{=tex}(1-`\alpha`{=tex}) \]

where:

\[ `\alpha `{=tex}= `\frac{2}{N+1}`{=tex} \]

Use (N=9) for EMA 9 and (N=21) for EMA 21.

## 3. Long-entry conditions

A stock is eligible for a long entry only when **all** the following
conditions are true.

### A. 15-minute trend filter

On the latest completed 15-minute candle:

-   EMA 9 is greater than EMA 21.

This establishes the higher-timeframe bullish bias.

### B. 5-minute confirmation

On the latest completed 5-minute candle:

-   EMA 9 is greater than EMA 21.

Optional quality filter (recommended for testing, not mandatory in the
base strategy):

-   EMA 9 is higher than its value on the previous completed 5-minute
    candle.
-   EMA 21 is higher than its value on the previous completed 5-minute
    candle.

### C. 1-minute entry trigger

On a newly completed 1-minute candle, detect a fresh bullish crossover:

-   Previous completed 1-minute candle: EMA 9 was less than or equal to
    EMA 21.
-   Latest completed 1-minute candle: EMA 9 is greater than EMA 21.

In logical form:

``` text
previousEma9 <= previousEma21
AND
currentEma9 > currentEma21
```

The crossover must be evaluated once per completed 1-minute candle, not
on every incoming tick.

### D. Combined entry rule

``` text
IF
    latestCompleted15m.EMA9 > latestCompleted15m.EMA21
AND latestCompleted5m.EMA9  > latestCompleted5m.EMA21
AND previousCompleted1m.EMA9 <= previousCompleted1m.EMA21
AND latestCompleted1m.EMA9   > latestCompleted1m.EMA21
AND instrument is eligible for trading
AND risk and order checks pass
THEN
    generate LONG entry signal
```

Submit the entry only after the 1-minute candle has closed and the
signal has been validated.

## 4. Entry execution

When a valid signal is generated:

1.  Confirm the quote/tick is fresh and the instrument is tradable.
2.  Confirm the market is within the configured entry window.
3.  Confirm there is no existing open position in the same instrument.
4.  Confirm the configured maximum number of concurrent trades has not
    been reached.
5.  Calculate order quantity using the configured capital and risk
    limits.
6.  Verify available funds and applicable charges.
7.  Place the buy order using the configured order type.
8.  Confirm the order execution and actual filled quantity/average price
    before recording the position as open.
9.  If the order is partially filled, manage only the confirmed filled
    quantity. Handle the unfilled remainder according to the order
    policy.
10. Store the signal time, candle values, EMA values, timeframe
    confirmations, order details, and entry reason for audit.

Do not assume an order was filled merely because it was submitted.

## 5. Exit logic

The entry strategy in this document is long-only. Define and configure
exits separately.

Suggested baseline exit signal:

-   Exit when a completed 1-minute candle produces a bearish crossover:
    -   Previous EMA 9 \>= previous EMA 21; and
    -   Current EMA 9 \< current EMA 21.

Risk protection:

-   Attach or maintain a protective stop-loss based on the system's
    approved risk policy.
-   A stop-loss must not be omitted while waiting for an EMA exit.
-   Account for brokerage, taxes, exchange charges, slippage, and other
    applicable costs when evaluating net P&L.
-   Reconcile the broker's actual filled quantity and average price
    before calculating position P&L.

A 5-minute bearish crossover can be evaluated as an optional earlier or
more conservative exit filter, but its behavior must be tested
independently before use.

## 6. Signal invalidation and duplicate prevention

Reject or ignore an entry signal when:

-   Either the 15-minute or 5-minute trend filter is no longer bullish
    on its latest completed candle.
-   The 1-minute event is not a fresh crossover.
-   The signal has already been processed for that instrument and candle
    timestamp.
-   Market data is stale, missing, out of order, or inconsistent.
-   Required candle history is insufficient to calculate stable EMA
    values.
-   The instrument is halted, not tradable, or otherwise rejected by the
    broker.
-   Risk, funds, position-count, or market-hours checks fail.

Use an idempotency key such as:

``` text
InstrumentToken + StrategyId + EntryTimeframe + CompletedCandleTimestamp
```

This prevents repeated orders from multiple ticks or repeated processing
of the same candle.

## 7. Multi-timeframe candle synchronization

For every 1-minute candle close:

1.  Finalize the 1-minute candle.
2.  Update 1-minute EMA 9 and EMA 21.
3.  If a 5-minute candle has just completed, finalize it and update
    5-minute EMAs.
4.  If a 15-minute candle has just completed, finalize it and update
    15-minute EMAs.
5.  Read the most recent **completed** 5-minute and 15-minute EMA
    states.
6.  Evaluate the entry rule once for the completed 1-minute candle.

For example, a 5-minute candle should be finalized only after all five
constituent 1-minute intervals have completed. A 15-minute candle should
be finalized only after all fifteen constituent intervals have
completed.

Use exchange timestamps and the exchange timezone (IST for NSE) to align
candle boundaries. Handle missing intervals explicitly; do not silently
create misleading candles from absent data.

## 8. Pseudocode

``` text
OnCompletedOneMinuteCandle(instrument):

    update oneMinute EMA9 and EMA21

    if a fiveMinute candle has completed:
        finalize fiveMinute candle
        update fiveMinute EMA9 and EMA21

    if a fifteenMinute candle has completed:
        finalize fifteenMinute candle
        update fifteenMinute EMA9 and EMA21

    if required candle history is insufficient:
        return

    if market data is stale or invalid:
        return

    if instrument already has an open position:
        return

    if maximum concurrent positions reached:
        return

    if market is outside entry window:
        return

    if latest completed 15m EMA9 <= EMA21:
        return

    if latest completed 5m EMA9 <= EMA21:
        return

    if previous completed 1m EMA9 > previous completed 1m EMA21:
        return

    if latest completed 1m EMA9 <= latest completed 1m EMA21:
        return

    if this candle's signal was already processed:
        return

    calculate quantity and risk
    include estimated charges and slippage

    if funds, quantity, and risk checks pass:
        place buy order
        confirm fills
        persist confirmed position and signal details
```

## 9. Configuration suggestions

Keep strategy parameters configurable rather than hardcoding them.

  Setting                        Suggested default
  ------------------------------ --------------------------------------
  Strategy direction             Long only
  Trend timeframe                15 minutes
  Confirmation timeframe         5 minutes
  Entry timeframe                1 minute
  Fast EMA period                9
  Slow EMA period                21
  Signal evaluation              Completed 1-minute candle
  Higher-timeframe evaluation    Completed candles only
  Entry trigger                  Fresh 1-minute bullish crossover
  Duplicate signal handling      One signal per instrument per candle
  Protective stop-loss           Required; configured risk policy
  Maximum concurrent positions   Existing trading configuration
  Paper trading                  Enable during validation

These are starting settings, not optimized parameters. Do not loosen the
crossover or timeframe rules without testing the resulting strategy
separately.

## 10. Logging and monitoring

For every evaluated signal, log:

-   Instrument symbol and token
-   Exchange timestamp in IST
-   Completed candle timestamps for all three timeframes
-   1-minute EMA 9 and EMA 21, previous and current
-   5-minute EMA 9 and EMA 21
-   15-minute EMA 9 and EMA 21
-   Each condition's pass/fail result
-   Signal accepted or rejection reason
-   Quote freshness and last tick timestamp
-   Proposed quantity, available funds, estimated charges, and risk
-   Order ID, order status, filled quantity, and average fill price

Use sufficient precision for EMA comparisons and avoid rounding values
before crossover detection.

## 11. Backtesting and rollout checklist

Before live deployment:

-   [ ] Verify EMA calculations against a trusted chart/data source.
-   [ ] Verify 1-minute, 5-minute, and 15-minute candle boundaries.
-   [ ] Confirm higher-timeframe values use completed candles only.
-   [ ] Test bullish crossover detection at candle boundaries.
-   [ ] Test duplicate ticks and repeated candle-close events.
-   [ ] Test missing candles, reconnects, stale ticks, and out-of-order
    ticks.
-   [ ] Include brokerage, taxes, exchange charges, slippage, and
    partial fills in results.
-   [ ] Backtest across different market conditions and multiple liquid
    stocks.
-   [ ] Measure win rate, average net profit/loss, drawdown, trade
    frequency, and costs.
-   [ ] Run paper trading and compare generated signals with live
    charts.
-   [ ] Enable live trading only after the implementation and risk
    controls are verified.

## 12. Strategy summary

**15-minute bullish trend + 5-minute bullish confirmation + fresh
1-minute bullish EMA crossover = long-entry signal.**

The 1-minute crossover is the trigger, while the 5-minute and 15-minute
completed candles act as trend filters. The strategy should evaluate
entries only at candle close, prevent duplicate signals, and always
enforce independent risk and protective-stop controls.
