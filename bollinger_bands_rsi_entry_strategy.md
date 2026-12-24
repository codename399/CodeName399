# Bollinger Bands + RSI Entry Strategy

> **Source:** Instagram strategy video supplied in this conversation.  
> **Scope:** This document captures the chart setup and entry pattern visible in the video. Some indicator settings and execution rules are not legible or explicitly confirmed, so they are marked as assumptions rather than presented as facts.

## 1. Strategy overview

The video demonstrates a **long/buy setup using Bollinger Bands and RSI**:

- Bollinger Bands are displayed on the price chart.
- RSI is displayed in a separate lower panel, together with a smoother signal/average line.
- The illustrated setup occurs after price has moved down towards the lower Bollinger Band and RSI has entered an oversold area.
- The example then shows RSI turning upward and crossing above its smoother line, followed by a bullish price recovery.
- A long-position risk/reward box is shown, with the stop area below the entry and the profit area above it.

The central idea is to look for a potential reversal from a short-term oversold condition, rather than buying simply because price touches the lower band.

## 2. Indicators and chart setup

| Component | Visible use | Setting |
|---|---|---|
| Bollinger Bands | Upper, middle and lower bands on price | Not clearly readable in the video |
| RSI | Momentum/oversold confirmation in a lower panel | Period not clearly readable |
| RSI smoothing line | Used alongside RSI; appears to help identify an upward cross | Type and period not clearly readable |
| Candlesticks | Price-action confirmation | Chart timeframe not clearly readable |

**Implementation defaults (not confirmed by the video):** If the exact settings cannot be recovered, begin testing with Bollinger Bands (20-period, 2 standard deviations), RSI (14-period), and a 9-period simple moving average of RSI. Keep these values configurable.

## 3. Long-entry logic represented by the example

Treat the following as a practical interpretation of the chart shown:

1. **Oversold context:** RSI moves into the oversold region. A conventional starting threshold is 30; the video does not make the exact threshold legible.
2. **Lower-band context:** Price reaches or moves close to the lower Bollinger Band. A band touch by itself is not an entry.
3. **Momentum turn:** RSI stops falling and turns upward.
4. **RSI confirmation:** RSI crosses above its smoothing/signal line while recovering from the oversold region.
5. **Price confirmation:** Look for a bullish candle/recovery near the lower band. The video illustrates a sharp upward recovery after the RSI turn.
6. **Entry:** Consider a buy after the confirmation candle closes, rather than entering while the candle and RSI cross are still forming.

The exact order and strictness of these conditions should be validated against the original creator's explanation; the video frames alone do not establish every rule.

## 4. Stop-loss and target

The video shows a long-position risk/reward drawing:

- Stop-loss is below the local swing low / setup low.
- The profit target is above the entry.
- The drawing appears to show a larger reward area than risk area, but the exact ratio is not readable.

For a testable implementation, define:

- `entryPrice` = confirmed entry price after the signal candle closes.
- `stopPrice` = below the setup swing low, with a configurable buffer.
- `riskPerShare` = `entryPrice - stopPrice`.
- `targetPrice` = `entryPrice + (riskPerShare * rewardRiskRatio)`.

Use a configurable `rewardRiskRatio` (for example, 2.0) only as an implementation choice; it is **not confirmed** by the video.

Reject the trade if `stopPrice >= entryPrice`, the stop distance is invalid, or the expected reward does not justify estimated charges and slippage.

## 5. Pseudocode

```text
for each completed candle:
    update Bollinger Bands
    update RSI
    update RSI smoothing line

    oversoldContext =
        RSI is at or below configured oversold threshold
        within the configured recent lookback

    lowerBandContext =
        price touched or came within configured tolerance
        of the lower Bollinger Band during the setup

    rsiBullishCross =
        RSI_previous <= RSI_signal_previous
        AND RSI_current > RSI_signal_current

    rsiRecovering =
        RSI_current > RSI_previous

    bullishPriceConfirmation =
        completed candle satisfies configured bullish confirmation rule

    if no open position
       AND oversoldContext
       AND lowerBandContext
       AND rsiBullishCross
       AND rsiRecovering
       AND bullishPriceConfirmation:

        entryPrice = executable buy price
        stopPrice = setup swing low - configured buffer
        riskPerShare = entryPrice - stopPrice
        targetPrice = entryPrice + riskPerShare * rewardRiskRatio

        if riskPerShare > 0
           AND expected net reward after costs is acceptable:
            submit buy order
```

## 6. Exit rules

- Exit at the stop-loss if price reaches the stop.
- Exit at the target if price reaches the target.
- Do not move the stop farther away to avoid taking a loss.
- Define a time-based exit separately if the strategy is used for intraday trading.
- Account for brokerage, taxes/fees, spread and slippage when evaluating net results.

The video does not clearly establish an RSI-based exit or a specific trailing-stop rule. Do not add one unless it is deliberately chosen and tested.

## 7. Suggested configurable parameters

| Parameter | Suggested initial value | Status |
|---|---:|---|
| Bollinger period | 20 | Assumption for testing |
| Bollinger standard deviation | 2.0 | Assumption for testing |
| RSI period | 14 | Assumption for testing |
| RSI signal type | SMA | Assumption for testing |
| RSI signal period | 9 | Assumption for testing |
| Oversold threshold | 30 | Conventional test value; not confirmed |
| Lower-band proximity | Configurable | Not specified in video |
| Swing-low lookback | Configurable | Not specified in video |
| Stop buffer | Configurable | Not specified in video |
| Reward/risk ratio | 2.0 | Example only; not confirmed |
| Entry evaluation | On completed candle | Conservative implementation choice |

## 8. Important implementation notes

- Calculate signals using completed candles to avoid acting on temporary intrabar RSI crosses.
- Use the same candle timeframe for price, Bollinger Bands and RSI.
- Avoid repeated entries from the same oversold-and-cross event; require a fresh setup after a reset.
- Add spread, slippage, brokerage and all applicable charges to the trade evaluation.
- For live execution, use the actual executable ask/bid or order-fill price rather than assuming the candle close is the fill.
- Log the indicator values, band values, signal candle, entry, stop, target and rejection reason for every evaluated setup.

## 9. What the source does not establish clearly

The supplied video does not make the following details reliably readable:

- Exact Bollinger Bands period and deviation.
- Exact RSI period and oversold/overbought thresholds.
- RSI smoothing-line type and period.
- Exact candle timeframe.
- Whether the entry requires a candle close above a particular price level.
- Exact stop buffer and reward/risk ratio.
- Any short/sell-side rules.

These should remain configurable and should not be treated as confirmed source rules.

## 10. Validation checklist

Before using this strategy with real money:

- [ ] Confirm indicator settings from the original creator or a clearer source.
- [ ] Test the long-entry conditions on historical candle data.
- [ ] Include realistic charges, spread and slippage.
- [ ] Check performance across different market regimes and liquid stocks.
- [ ] Measure win rate, average win/loss, expectancy and maximum drawdown.
- [ ] Paper trade before enabling live orders.

**Risk note:** Bollinger Band touches and RSI crosses can remain oversold or produce false signals in strong downtrends. This is a setup hypothesis, not a guaranteed reversal signal.
