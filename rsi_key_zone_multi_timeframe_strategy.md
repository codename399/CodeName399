# RSI Key-Zone Multi-Timeframe Trading Strategy

## 1. Strategy Overview

This strategy uses the **Relative Strength Index (RSI)** to identify the dominant trend, recognize pullbacks, and time entries. It is based on RSI *zones* rather than treating the traditional 70/30 levels as automatic sell/buy signals.

The same zone concept is applied across timeframes:

- **Bullish key zone:** RSI 40–80
- **Bearish key zone:** RSI 20–60
- **Midpoint:** RSI 50

An RSI reading above 70 is not automatically a sell signal during a strong uptrend. Likewise, an RSI reading below 30 is not automatically a buy signal during a strong downtrend.

## 2. RSI Interpretation

### Bullish market

- In a strong uptrend, RSI generally moves within the **40–80** range.
- The **40–45** area acts as a bullish pullback/support zone.
- RSI repeatedly turning upward from this area is a sign that bullish momentum may be continuing.
- RSI can remain above 70 for an extended period. Do not sell solely because RSI is overbought.

### Bearish market

- In a strong downtrend, RSI generally moves within the **20–60** range.
- The **55–60** area acts as a bearish pullback/resistance zone (the upper part of the bearish range).
- RSI turning downward from this area can indicate that bearish momentum is continuing.
- RSI can remain below 30 for an extended period. Do not buy solely because RSI is oversold.

> The video illustrates the bearish zone and its RSI behaviour, but does not provide a fully specified short-entry checklist. Do not invent one; treat short-side execution as requiring a separately defined rule.

## 3. Multi-Timeframe Trend Structure

Use higher timeframes to establish direction and lower timeframes to find the entry.

The illustrated timeframe hierarchy is:

1. **Daily (1D):** Primary trend / broad market structure.
2. **Hourly (1H):** Confirm the same structure and trend direction.
3. **15-minute (15M):** Identify the pullback and setup.
4. **Lower execution timeframe:** The video emphasizes applying the same RSI-zone rule on every timeframe, but does not specify a separate exact execution timeframe.

The video also illustrates the hierarchy as **1D > 1H > 15M**: the higher timeframe establishes the structure, while the lower timeframe provides a smaller pullback opportunity.

## 4. Long Entry Setup — Three Steps

A long setup requires all three conditions:

### Step 1 — Higher-timeframe bullish bias

- On the higher timeframe, RSI should be **above 50** and behaving within the bullish zone.
- Prefer a market where the larger-timeframe structure is bullish.
- Do not take a long merely because a lower-timeframe RSI reaches 30.

### Step 2 — Lower-timeframe pullback

- On the smaller timeframe, wait for RSI to pull back into the **40–45** area.
- This is the bullish key zone.
- The idea is to enter on a small pullback in the direction of the larger trend, rather than chase an extended move.

### Step 3 — Bullish confirmation

- Wait for a **green candle**.
- RSI must turn upward.
- When the green candle appears and RSI is rising from the pullback zone, the video identifies this as the entry signal.

**Long entry summary:** Higher-timeframe RSI > 50 in the bullish zone + lower-timeframe RSI pullback to 40–45 + green candle with RSI turning up.

## 5. RSI Zone Shift — Early Trend-Warning Signal

A change in RSI behaviour can provide an early warning that the trend may be changing, even while price still appears to be moving in its previous direction.

The video illustrates a bullish-to-bearish shift as follows:

- RSI falls through the bullish key-zone floor around **40**.
- On a subsequent recovery, RSI fails to reclaim **60**.
- This change in the RSI range is presented as the **first signal** that the trend may have changed.

For a bearish-to-bullish shift, the video shows the corresponding concept of a move out of the bearish RSI range. It does not specify a complete numerical confirmation sequence for that reversal, so do not assume an exact rule beyond the zones described above.

Treat a zone shift as a warning / trend assessment signal, not as an automatic order by itself. Confirm the price structure and the relevant higher timeframes.

## 6. Important Rules

- Apply the RSI key-zone concept consistently across timeframes.
- Use the higher timeframe to determine the dominant direction.
- Use the lower timeframe to identify a pullback in the direction of that trend.
- In a bullish trend, RSI 40–45 is the illustrated pullback area.
- A green candle together with RSI turning upward is the illustrated long-entry confirmation.
- Do not automatically sell at RSI 70 or buy at RSI 30.
- An overbought RSI reading can reflect strength in a strong uptrend; an oversold reading can reflect strength in a strong downtrend.
- RSI is a lagging indicator. The video explicitly notes that RSI follows price rather than leading it.
- A zone shift is an early warning, not proof that price has already reversed.

## 7. Pseudocode — Long Setup

```text
IF higher_timeframe_RSI > 50
   AND higher_timeframe_structure_is_bullish
   AND lower_timeframe_RSI is in the 40–45 pullback zone
   AND current_candle_is_green
   AND lower_timeframe_RSI_is_turning_up
THEN
   generate LONG ENTRY signal
```

The pseudocode expresses the three-step setup shown in the video. Candle-close handling, order type, stop-loss, position sizing, profit target, exit rules, and risk limits are **not specified** in the video and must be defined separately before automation.

## 8. Parameters Shown in the Video

| Item | Value / interpretation |
|---|---|
| Bullish RSI range | 40–80 |
| Bullish pullback zone | 40–45 |
| Bearish RSI range | 20–60 |
| Midpoint reference | 50 |
| Traditional overbought level | 70 — not an automatic sell |
| Traditional oversold level | 30 — not an automatic buy |
| Timeframe hierarchy | 1D > 1H > 15M |
| Long confirmation | Green candle + RSI turning upward |

## 9. Rules Not Defined by the Source Video

The video does not specify the following. They must not be assumed by an implementation:

- RSI calculation period or price source.
- Exact candle-close versus intrabar signal timing.
- A complete short-entry trigger.
- Stop-loss placement or exit conditions.
- Profit target, trailing stop, or risk/reward ratio.
- Position sizing, maximum trades, or capital allocation.
- Exact rules for resolving conflicting signals between timeframes.

These should be added as separate, explicitly approved strategy requirements before enabling automated trading.
