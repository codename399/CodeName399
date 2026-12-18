# Instructions: Implement the New Filtered EMA9/EMA21 Strategy

Replace the existing entry-signal rules with the strategy below. Keep
the existing application architecture, services, data models, order
handling, risk management, configuration conventions, and unrelated
functionality unchanged. Do not perform unrelated refactoring.

## 1. Timeframes and indicators

-   Use completed 1-minute candles for entry evaluation.
-   Use the latest completed 5-minute candle for trend confirmation.
-   Calculate EMA9 and EMA21 on both timeframes.
-   Calculate 1-minute session VWAP.
-   Calculate 1-minute ADX(14) and ATR(14).
-   Calculate the average volume of the previous 20 completed 1-minute
    candles.
-   Use precision of 6 decimal places for EMA comparison and crossover
    detection. Avoid unnecessary rounding during intermediate
    calculations.
-   Use the same candle source and consistent indicator calculation
    rules throughout.

## 2. Mandatory buy conditions

Generate a buy signal only when **all** the following conditions are
satisfied.

### A. Five-minute bullish trend

Using the latest completed 5-minute candle:

``` text
EMA9_5m > EMA21_5m
EMA21_5m_current > EMA21_5m_two_completed_candles_ago
```

### B. Fresh one-minute bullish crossover

Using consecutive completed 1-minute candles:

``` text
PreviousEMA9_1m <= PreviousEMA21_1m
CurrentEMA9_1m > CurrentEMA21_1m
```

The crossover must occur on the current completed candle. Do not enter
merely because EMA9 is already above EMA21.

### C. One-minute EMA21 must be rising

``` text
CurrentEMA21_1m > PreviousEMA21_1m
```

### D. EMA gap must be expanding

``` text
CurrentGap  = CurrentEMA9_1m - CurrentEMA21_1m
PreviousGap = PreviousEMA9_1m - PreviousEMA21_1m

CurrentGap > PreviousGap
```

Also calculate:

``` text
NormalizedGap = CurrentGap / ATR14_1m
```

Make any minimum normalized-gap threshold configurable. Do not invent or
hardcode an untested threshold. Reject the signal if ATR is zero or
unavailable.

### E. Price confirmation

Both conditions must be true on the completed crossover candle:

``` text
CurrentClose_1m > CurrentSessionVWAP
CurrentClose_1m > PreviousCandleHigh_1m
```

### F. Volume confirmation

Calculate the average using the previous 20 completed candles, excluding
the current candle:

``` text
VolumeRatio = CurrentCandleVolume / AverageVolumePrevious20Candles
```

Initial configurable threshold:

``` text
VolumeRatio >= 1.2
```

Reject the signal if volume data or the average is invalid. If possible,
account for normal intraday time-of-day volume patterns.

### G. ADX confirmation

Initial configurable threshold:

``` text
ADX14_1m >= 20
```

ADX is a trend-strength filter, not a direction indicator. Do not use it
as a substitute for bullish trend confirmation.

### H. ATR / low-volatility protection

Calculate:

``` text
ATRPercent = (ATR14_1m / CurrentClose_1m) * 100
```

Make the minimum ATR percentage configurable and determine its value
through backtesting. Reject invalid or zero ATR values.

## 3. Entry execution rules

-   Evaluate entry conditions only after the 1-minute candle is fully
    closed.
-   Use only finalized candles and indicator values; never use an
    unfinished candle.
-   Once all mandatory conditions pass, generate the entry signal for
    that crossover candle.
-   Do not wait for a later pullback or recovery.
-   Do not enter later using a stale crossover if the signal was not
    executable at the intended time.
-   In backtesting, model execution at the next realistically executable
    price unless execution at the candle close can be justified. Include
    slippage and transaction costs.
-   Preserve the existing order placement, quantity calculation, funds
    checks, and risk controls.

## 4. Duplicate signals and repeated crossovers

-   Allow only one entry attempt per fresh bullish crossover event.
-   Do not submit duplicate orders for the same candle or crossover.
-   Do not create another entry while an entry is pending or a position
    is open.
-   After a trade closes, apply the existing cooldown mechanism if
    available; otherwise make cooldown configurable.
-   A new entry requires a fresh crossover event. Never reuse a
    previously consumed crossover.
-   Ensure repeated processing of the same candle cannot generate
    duplicate signals or orders.

## 5. Invalid or missing data

Reject the entry when required candle or indicator data is missing,
stale, invalid, or not finalized. Handle zero denominators safely. Do
not silently substitute zero values for unavailable VWAP, volume
average, ADX, or ATR.

## 6. Logging

For every evaluated candidate, log:

-   Instrument and completed candle timestamp (IST).
-   1-minute and 5-minute EMA9/EMA21 values.
-   Previous and current EMA gaps.
-   EMA21 slope checks.
-   VWAP, candle close, and previous candle high.
-   Current volume, previous-20-candle average, and volume ratio.
-   ADX, ATR, ATR percentage, and normalized EMA gap.
-   Pass/fail result for every condition.
-   Final decision and clear rejection reason.

## 7. Validation before enabling live trading

-   Compare the new strategy with the existing basic 1-minute EMA9/EMA21
    crossover using the same historical data and execution assumptions.
-   Test each filter incrementally to identify whether it improves net
    expectancy rather than assuming it does.
-   Report trade count, win rate, net P&L after all costs, average net
    P&L per trade, profit factor, maximum drawdown, and results by
    instrument and time of day.
-   Use chronological training, validation, and untouched out-of-sample
    periods. Avoid look-ahead and overfitting.
-   Forward-test in paper trading before considering live deployment.
-   Keep live auto-trading disabled until results are reviewed and
    explicitly approved.

## 8. Scope restrictions

-   Change only the existing entry strategy logic and the minimum
    supporting code/configuration needed for these conditions.
-   Reuse existing candle, indicator, market-data, logging, and trading
    services wherever possible.
-   Do not introduce a new architecture or duplicate existing services.
-   Do not change the existing exit strategy, stop-loss, target,
    quantity calculation, brokerage/charges calculation, position
    limits, or order lifecycle unless a change is strictly required to
    integrate the new entry rules. If a required dependency is missing,
    explain it instead of inventing new behavior.
-   Do not remove or alter unrelated features or configuration.
-   Do not claim that the filters eliminate false signals or guarantee
    profitability.

**Core rule:** Buy only on a fresh completed 1-minute EMA9 bullish
crossover when the completed 5-minute trend, 1-minute EMA momentum,
VWAP, price action, volume, ADX, and ATR checks all agree.
