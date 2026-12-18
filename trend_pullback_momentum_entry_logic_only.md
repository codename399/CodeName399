# Entry Logic Implementation Instructions

## Strategy: Trend + Pullback + Momentum

### Objective

Implement only the entry-signal logic for an intraday strategy that
trades in the direction of an established trend after a controlled
pullback and confirmation that momentum is resuming.

Do not implement exits, stop-loss management, position sizing, order
placement, brokerage calculations, portfolio management, or backtesting
as part of this specification.

## 1. Candle timeframes

-   Use completed **5-minute candles** to determine the broader intraday
    trend and market structure.
-   Use completed **1-minute candles** to detect the pullback and
    identify the entry trigger.
-   Ensure candles are timestamped, ordered, and formed consistently.
-   Do not use future data or values from an unfinished candle for a
    confirmed entry signal.

## 2. Indicators

Calculate the following values:

-   **VWAP:** intraday volume-weighted average price.
-   **20-period EMA:** calculated on the 5-minute and 1-minute series as
    required by the entry rules.
-   **Volume:** volume for each completed candle.
-   **ATR:** optional volatility context; it is not an independent entry
    trigger.

Use consistent indicator calculation methods. Keep periods and
thresholds configurable. Do not assume that an indicator value alone
proves a trend or creates an entry.

## 3. Long-entry logic

Evaluate the following stages in order. A long entry signal is valid
only when all required stages pass.

### Stage A --- Identify a bullish 5-minute trend

Classify the 5-minute context as bullish when:

1.  The recent market structure shows higher highs and higher lows.
2.  Price is above VWAP.
3.  The 20 EMA is rising, and price is preferably above the 20 EMA.
4.  The recent swing structure has not been invalidated.

Use a consistent swing-high and swing-low detection method. Do not
classify a trend from one candle or from an EMA condition alone.

If the structure is unclear, conflicting, or range-bound, return **No
Entry**.

### Stage B --- Detect a controlled 1-minute pullback

After a bullish 5-minute trend is established, identify a temporary
downward retracement on the 1-minute chart.

A valid pullback must:

1.  Occur after an identifiable bullish price impulse.
2.  Move against the bullish direction without breaking the meaningful
    higher low that supports the 5-minute bullish structure.
3.  Show a controlled retracement rather than a sharp bearish reversal.
4.  Preferably show weakening downside momentum or reduced selling
    volume, when reliable volume data is available.
5.  Approach a relevant support area, such as the 1-minute 20 EMA, VWAP,
    or a prior breakout area.

A touch of VWAP, EMA, or a support area is **not** an entry signal. It
only helps identify a possible pullback location.

Define and implement the pullback start, end, swing points, and
invalidation rules explicitly. Do not label a pullback retrospectively
using future candles.

### Stage C --- Confirm bullish momentum resumption

After a valid pullback, wait for a completed 1-minute candle that
confirms buyers are regaining control.

Use this trigger:

1.  Identify the most recent minor swing high formed during the
    pullback.
2.  Wait for a completed bullish 1-minute candle to close above that
    swing-high level.
3.  Where reliable volume is available, require the trigger candle's
    volume to show stronger participation than the pullback candles,
    using a configurable comparison rule.
4.  Confirm that the 5-minute bullish trend remains valid at the trigger
    candle close.

Only when all required conditions pass, emit a **Long Entry Signal**.

Do not enter merely because: - Price touches the 20 EMA or VWAP. - A
bullish candle appears without breaking the defined trigger level. - An
EMA crossover occurs. - Price rises during an unfinished candle.

### Entry signal timing

-   Evaluate the trigger after the 1-minute candle has fully closed.
-   Record the trigger candle close time and the exact swing-high level
    broken.
-   Emit the signal at most once for a given pullback/trigger event.
-   The execution system must decide how to act on the signal. Do not
    assume a fill at the trigger candle close if that price was not
    available after confirmation.

## 4. Short-entry logic

Implement the mirrored logic only if short signals are required and
permitted by the trading system.

### Stage A --- Identify a bearish 5-minute trend

Require:

1.  Lower highs and lower lows in recent 5-minute market structure.
2.  Price below VWAP.
3.  A falling 20 EMA, with price preferably below it.
4.  No invalidation of the recent bearish swing structure.

If the structure is unclear or range-bound, return **No Entry**.

### Stage B --- Detect a controlled 1-minute pullback

After a bearish trend is established, identify a temporary upward
retracement.

Require:

1.  An identifiable preceding bearish impulse.
2.  A controlled upward retracement.
3.  No break above the meaningful lower high supporting the bearish
    structure.
4.  Preferably weakening upside momentum or reduced buying volume, where
    reliable volume data is available.
5.  A possible reaction near resistance, such as the 1-minute 20 EMA,
    VWAP, or a prior breakdown area.

A resistance touch is not an entry signal.

### Stage C --- Confirm bearish momentum resumption

1.  Identify the most recent minor swing low formed during the pullback.
2.  Wait for a completed bearish 1-minute candle to close below that
    swing-low level.
3.  Where reliable volume is available, require stronger participation
    than during the pullback, using a configurable comparison rule.
4.  Confirm that the 5-minute bearish trend remains valid.

Only when all required conditions pass, emit a **Short Entry Signal**.

## 5. No-entry conditions

Return **No Entry** when:

-   The 5-minute market structure is unclear or sideways.
-   Price repeatedly crosses VWAP and directional bias is ambiguous.
-   The pullback invalidates the trend's defining swing point.
-   No completed momentum-resumption trigger exists.
-   The trigger candle is incomplete.
-   Required candle, quote, or indicator data is missing, stale,
    duplicated, or invalid.
-   The signal would rely on future candle information.
-   A signal has already been emitted for the same pullback/trigger
    event.

Do not weaken conditions automatically to force a signal.

## 6. Required implementation behavior

-   Separate trend classification, pullback detection, trigger
    detection, and signal generation into independently testable methods
    or components.
-   Make swing detection and pullback definitions deterministic and
    configurable.
-   Maintain enough recent candle history to identify the relevant
    impulse, pullback, and swing points.
-   Evaluate signals only when a new completed 1-minute candle is
    available.
-   Use the latest completed 5-minute candle for trend confirmation; do
    not accidentally use a partially formed 5-minute candle.
-   Prevent duplicate signals for the same trigger event.
-   Log every evaluated setup, including rejected setups and the exact
    reason for rejection.
-   Do not silently substitute missing indicator values or market data.
-   Keep long and short logic symmetric where appropriate, while
    respecting the different swing-high and swing-low definitions.

## 7. Entry decision output

For every evaluated instrument, return a structured result containing:

-   Instrument identifier.
-   Evaluation timestamp in IST.
-   Direction: `Long`, `Short`, or `NoEntry`.
-   5-minute trend classification.
-   Relevant 5-minute swing highs and lows.
-   VWAP and 20 EMA values used.
-   Pullback start and end timestamps.
-   Pullback swing high/low and validity status.
-   Momentum trigger candle timestamp.
-   Trigger level and candle close.
-   Volume confirmation result, or `NotAvailable` if volume is not
    reliable.
-   Final decision.
-   Explicit reason for acceptance or rejection.

## 8. Rules the implementation must preserve

1.  **Trend first:** establish direction using 5-minute market structure
    and directional context.
2.  **Pullback second:** wait for a controlled 1-minute retracement that
    does not invalidate the trend.
3.  **Momentum confirmation third:** require a completed 1-minute close
    beyond the defined pullback swing level.
4.  **No premature entry:** indicator touches, isolated candles, and EMA
    crossovers are not sufficient entry triggers.
5.  **No look-ahead:** every decision must use only information
    available at that decision time.
6.  **No forced trades:** if any required stage fails, return `NoEntry`.
