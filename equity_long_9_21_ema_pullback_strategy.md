# Equity Intraday LONG Entry Strategy
## 9 EMA + 21 EMA Crossover, Pullback and Breakout

**Version:** 1.0  
**Market:** Indian cash equities (NSE/BSE)  
**Direction:** LONG only  
**Reference:** Adapted from the uploaded video showing the 9–21 EMA crossover → pullback → entry sequence. The video examples are bearish; this document mirrors the setup for bullish equity trades.

---

## 1. Strategy overview

The strategy does not buy immediately when EMA 9 crosses above EMA 21. It waits for price to pull back after the bullish crossover and enters only when price breaks above the pullback high.

**Sequence:**

1. Bullish EMA crossover.
2. Pullback towards the EMA area.
3. Pullback structure forms.
4. Price breaks above the pullback high.
5. Enter LONG.

Use completed candles for signal decisions. Do not use an unfinished candle to confirm a crossover or breakout.

## 2. Indicators and timeframe

- EMA 9: Exponential Moving Average of closing prices, period 9.
- EMA 21: Exponential Moving Average of closing prices, period 21.
- Suggested execution timeframe: **5-minute candles** to match the timeframe displayed in the video.
- Use the same candle timeframe for both EMAs and the pullback structure.
- Calculate EMA values from completed candles only.

For each completed candle:

```text
EMA9  = EMA(close, 9)
EMA21 = EMA(close, 21)
```

## 3. Entry conditions

### Step A — Bullish crossover

A bullish crossover is confirmed when:

```text
Previous EMA9 <= Previous EMA21
AND
Current EMA9 > Current EMA21
```

The current candle must be closed.

After the crossover, do not enter immediately. Start looking for a pullback.

### Step B — Pullback

Wait for price to retrace after the bullish crossover.

A valid pullback should:

- Move against the bullish direction (downwards or sideways).
- Approach the EMA 9 / EMA 21 area.
- Show a pause or slowing of the retracement rather than an uninterrupted collapse.
- Keep the bullish setup structurally valid; reject it if price makes a decisive breakdown below the relevant swing structure.

The video illustrates the two EMA lines coming close/touching around the pullback. Treat this as a visual setup characteristic, not a precisely defined numerical rule: the video does not specify an exact distance or formula for measuring the touch.

Do not assume that every candle must touch both EMAs.

### Step C — Identify the pullback range

Once the pullback has formed, record:

```text
PullbackHigh = highest high during the pullback
PullbackLow  = lowest low during the pullback
```

The pullback should be identifiable before the breakout trigger is evaluated. Do not keep moving the pullback boundaries after the breakout.

### Step D — LONG entry trigger

The bearish example in the video enters below the pullback low. For a LONG trade, reverse the trigger:

```text
Entry trigger = price breaks above PullbackHigh
```

Preferred confirmation:

- A completed candle closes above `PullbackHigh`.
- The breakout candle is not an abnormally large candle that makes the stop distance impractical.
- The price is still above EMA 21 and EMA 9 remains above EMA 21 at confirmation.

If using a stop/limit order during the breakout, define the order behaviour and slippage limit explicitly. A wick above the level that closes back below it is not a confirmed candle-close breakout.

**Entry price:** actual executable fill price, not the signal candle's close unless that is the actual fill.

## 4. Stop-loss

Initial stop-loss:

```text
StopLoss = PullbackLow
```

For a LONG trade, the stop is below the pullback structure. Apply a small buffer if required for tick size and normal price noise:

```text
StopLoss = PullbackLow - Buffer
```

The buffer must be configured and tested; do not choose it retrospectively to make a trade work.

Reject the trade if the stop distance is too large for the configured risk limit.

## 5. Target and risk-reward

Calculate per-share risk:

```text
RiskPerShare = EntryPrice - StopLoss
```

For a 1:2 risk-reward target:

```text
TargetPrice = EntryPrice + (2 * RiskPerShare)
```

This is the gross price target. For equity intraday trading, calculate expected net P&L after applicable brokerage, STT, exchange transaction charges, GST, SEBI charges, stamp duty and other applicable costs.

Do not treat a gross 1:2 target as a net 1:2 result. If the strategy requires a net 1:2 ratio, solve the target using the estimated total charges.

## 6. Trade rejection conditions

Reject the setup when:

- EMA 9 has not crossed above EMA 21 on a completed candle.
- The pullback has not formed clearly.
- Price breaks below the pullback low before the LONG trigger.
- Price does not break and close above the pullback high (for candle-close confirmation).
- The entry is too far from the pullback high, resulting in excessive slippage or an impractical stop distance.
- The calculated quantity is zero or violates the configured capital/risk limit.
- The expected net reward after charges does not meet the configured minimum.
- The market is outside configured trading hours or the entry cutoff has passed.
- A position is already open and the configured maximum number of open positions has been reached.

## 7. Quantity calculation

Use risk-based sizing:

```text
RiskBudget = AvailableTradingCapital * RiskPercentage
RiskPerShare = EntryPrice - StopLoss
QuantityByRisk = floor(RiskBudget / RiskPerShare)
QuantityByCapital = floor(AvailableTradingCapital / EntryPrice)

Quantity = min(QuantityByRisk, QuantityByCapital, MaxAllowedQuantity)
```

Also check the broker's applicable intraday margin, lot/tick constraints where relevant, and charges before placing the order.

Never increase quantity beyond the risk-based quantity merely because additional buying power is available.

## 8. Exit conditions

Exit the LONG position when the first applicable condition occurs:

1. Stop-loss is hit.
2. Target is hit.
3. A separately configured time-based square-off is reached.
4. A separately configured emergency/risk exit is triggered.

An EMA 9 crossing below EMA 21 can be used as an additional exit rule, but it should be explicitly enabled/configured. Do not silently substitute it for the initial stop-loss.

## 9. Pseudocode

```text
On every completed candle:

    calculate EMA9 and EMA21

    if no active setup:
        if previousEMA9 <= previousEMA21
           and currentEMA9 > currentEMA21:
            mark bullish crossover
            start pullback tracking

    if bullish setup is active and no position is open:
        update pullback high and pullback low

        if price breaks below pullback low before entry:
            invalidate setup

        else if pullback is complete
             and candle closes above pullback high
             and EMA9 > EMA21
             and close > EMA21:

            entryPrice = executable entry price
            stopLoss = pullback low - configured buffer

            calculate risk per share
            calculate quantity from risk and capital
            estimate all entry and exit charges

            if quantity is valid
               and net reward meets configured requirement:
                place LONG order
                attach/protect with stop-loss
                record entry reason and setup levels
            else:
                reject trade

    if position is open:
        monitor stop-loss, target and configured exit rules
        close position when an exit condition is met
```

## 10. Suggested trade log fields

Record the following for every setup, including rejected setups:

- Symbol and exchange
- Candle timeframe
- Crossover candle timestamp (IST)
- EMA 9 and EMA 21 at crossover
- Pullback start and end timestamps
- Pullback high and pullback low
- Whether the EMA lines came close/touched during pullback
- Breakout candle timestamp and close
- Signal price and actual fill price
- Stop-loss, target and risk per share
- Quantity and estimated charges
- Entry/rejection reason
- Exit price, exit reason and realised net P&L

## 11. Important implementation notes

- Use completed candles to avoid EMA crossover repainting/intrabar false signals.
- Prevent duplicate entries from the same crossover and pullback.
- Reset the setup after entry, invalidation or expiry.
- Define a maximum number of candles allowed for a pullback; this is a configurable parameter to be backtested.
- Use actual executable prices and realistic slippage in backtests.
- Test across multiple liquid NSE equities and different market conditions.
- Paper-trade before enabling live orders.

## 12. Video-derived points versus implementation assumptions

**Visible in the video:**

- 9–21 EMA crossover is the first step.
- A pullback follows the crossover.
- The example waits for price to break the pullback low for a bearish trade.
- The two EMA lines are shown coming close/touching around the pullback.
- The video uses a 5-minute chart in its example.

**Bullish adaptation / implementation choices in this document:**

- Reverse the bearish pullback-low breakdown into a bullish pullback-high breakout.
- Use a completed candle close above the pullback high as confirmation.
- Use the pullback low as the initial LONG stop-loss.
- Use a 1:2 gross risk-reward target as a configurable starting point.

The video does not provide exact numerical definitions for pullback length, EMA-line proximity, breakout buffer, stop buffer, or charges. These must be configured and validated with historical testing rather than presented as rules stated by the video.

---

**Risk note:** This is a strategy specification for testing, not a guarantee of profitability. Equity prices can gap through stop-loss levels, and actual fills and charges can change realised results.
