# Momentum Pullback and Support/Resistance Retest Strategy

## 1. Strategy Overview

This strategy looks for a strong directional move, waits for a pullback, identifies a support or resistance zone, and enters when price reacts from that zone.

The video illustrates the setup on a **30-minute XAUUSD chart**. The timeframe is therefore an example from the source, not a confirmed requirement for every instrument. For equity intraday implementation, make the chart timeframe configurable.

The strategy has four main steps:

1. Identify strong momentum.
2. Wait for the first opposite-colour candle.
3. Mark the relevant support/resistance zone and wait for a retest.
4. Enter on the first confirming candle at the zone; place a protective stop beyond the zone.

---

## 2. BUY Entry Logic

### Step 1 — Identify bullish momentum

Look for a strong upward move represented in the video by approximately **6–7 consecutive green (bullish) candles**.

Treat this as the initial momentum signal.

The video does not define numerical thresholds for candle size, volume, or minimum price movement. Do not invent these as mandatory rules; if needed, make them optional configurable filters.

### Step 2 — Wait for the first red candle

After the bullish momentum sequence, wait for the **first red (bearish) candle**.

This candle indicates the start of a pullback. Do not enter merely because the momentum sequence has appeared.

### Step 3 — Identify support and wait for a zone retest

Identify the support zone associated with the prior price reaction / breakout area shown in the video.

Wait for price to return to (tap) this support zone.

Do not enter before the retest. The chart example shows price revisiting the zone and then reacting upward.

The source does not provide a formula for automatically calculating zone boundaries. Keep zone identification configurable or implement it as a separately specified module.

### Step 4 — Confirm with the first bullish candle

When price is inside or reacting from the support zone, wait for a bullish green candle.

- Enter BUY on the first bullish confirmation candle at the support zone.
- Do not wait for a second bullish candle.
- The video explicitly highlights the first candle as valid and the second candle as not the intended confirmation.

**Entry timing:** The video does not explicitly specify whether to enter intrabar or only after the confirming candle closes. This must be decided as an implementation setting. A close-confirmed entry avoids acting on a candle that later changes colour, but may result in a different entry price from the illustration.

---

## 3. BUY Stop-Loss and Target

### Stop-loss

Place the stop-loss below the support zone, as illustrated in the video.

The source does not specify:
- A fixed percentage or point distance.
- A volatility-based buffer.
- Whether the stop should be below the zone boundary or below the confirming candle's low.

These details must be defined before live execution. Do not silently substitute an arbitrary stop calculation.

### Target

The video displays a target above the entry and describes a target, but does not provide a numerical target formula or risk/reward ratio.

Make target calculation a separately configurable rule. Do not assume a 1:2 ratio unless it is explicitly selected.

---

## 4. SELL / Short Entry Logic (Reverse Setup)

The video illustrates the reverse setup for selling:

1. Identify strong bearish momentum.
2. Wait for the first green (bullish) pullback candle.
3. Identify the resistance zone and wait for price to retest it.
4. Enter SELL when the first bearish red candle appears at the resistance zone.
5. Place the stop-loss above the resistance zone.
6. Set the target below the entry according to the separately configured target rule.

The video describes the first green candle during a sequence of red candles as resistance-related and emphasizes using the first candle rather than the second for confirmation.

---

## 5. Suggested Implementation State Flow

Use a state machine so the strategy does not enter prematurely or repeatedly on the same setup.

### BUY side

`IDLE`
- Scan for the bullish momentum sequence.

`BULLISH_MOMENTUM_FOUND`
- Record the momentum sequence.
- Wait for the first red candle.

`PULLBACK_STARTED`
- Identify / obtain the support zone.
- Wait until price retests the zone.

`WAITING_FOR_BULLISH_CONFIRMATION`
- Monitor candles while price is at the support zone.
- If the first bullish confirmation candle appears, proceed to entry.
- If price invalidates the support zone, cancel the setup and return to `IDLE`.

`BUY_SIGNAL`
- Submit the buy order according to the configured execution mode.
- Attach or calculate the stop-loss below support.
- Set target only if a target rule has been configured.

`POSITION_OPEN`
- Monitor stop-loss and target.
- Do not create another entry from the same setup.

`SETUP_COMPLETE`
- Reset the setup after the position is closed.

### SELL side

Implement the mirrored state flow:

`IDLE` → `BEARISH_MOMENTUM_FOUND` → `PULLBACK_STARTED` → `WAITING_FOR_BEARISH_CONFIRMATION` → `SELL_SIGNAL` → `POSITION_OPEN` → `SETUP_COMPLETE`.

---

## 6. Pseudocode

```text
For each completed candle:

    If no active setup:

        If approximately 6–7 consecutive bullish candles form:
            Record bullish momentum
            Set state = BULLISH_MOMENTUM_FOUND

        Else if approximately 6–7 consecutive bearish candles form:
            Record bearish momentum
            Set state = BEARISH_MOMENTUM_FOUND


    If state == BULLISH_MOMENTUM_FOUND:

        If first bearish candle appears:
            Mark pullback started
            Identify or obtain support zone
            Set state = WAITING_FOR_SUPPORT_RETEST


    If state == WAITING_FOR_SUPPORT_RETEST:

        If price retests support zone:
            Set state = WAITING_FOR_BULLISH_CONFIRMATION

        If support is invalidated:
            Reset setup


    If state == WAITING_FOR_BULLISH_CONFIRMATION:

        If first bullish candle confirms reaction at support:
            Generate BUY signal
            Stop-loss = below support zone
            Target = configured target rule, if enabled

        If support is invalidated:
            Reset setup


    Apply mirrored logic for bearish momentum,
    resistance retest, and first bearish confirmation.
```

---

## 7. Configurable Parameters

| Parameter | Description | Source status |
|---|---|---|
| Candle timeframe | Timeframe used for the setup | 30-minute example shown |
| Momentum candle count | Consecutive candles indicating momentum | Approximately 6–7 shown |
| Bullish momentum | Consecutive green candles | Shown |
| Bearish momentum | Reverse of bullish setup | Reverse setup illustrated |
| Pullback candle | First opposite-colour candle | Shown |
| Support zone | Zone used for bullish retest | Shown; calculation not defined |
| Resistance zone | Zone used for bearish retest | Shown; calculation not defined |
| Confirmation candle | First bullish candle at support / first bearish candle at resistance | Shown |
| Stop-loss | Beyond the relevant zone | Shown; exact buffer not defined |
| Target | Profit-taking level | Shown; calculation not defined |

---

## 8. Important Implementation Rules

- Process completed candles consistently; do not treat a temporarily green or red live candle as a confirmed candle unless intrabar execution is deliberately selected.
- Do not enter immediately after detecting momentum. Wait for the pullback and zone retest.
- Use the first confirmation candle at the zone. Do not delay until the second confirmation candle.
- Keep support/resistance zone detection separate from entry confirmation logic.
- Invalidate and reset a setup when its relevant zone is broken, according to a clearly defined invalidation rule.
- Prevent duplicate entries from the same setup.
- Keep BUY and SELL logic symmetrical.
- Record the momentum sequence, pullback candle, zone boundaries, confirmation candle, entry, stop-loss, and target for every signal.

## 9. Details Not Defined by the Source

The video does not fully specify the following. They must be clarified or made configurable before live trading:

1. Exact algorithm for detecting support and resistance zones.
2. Whether the 6–7 candle momentum count is strict or approximate.
3. Minimum candle body size or momentum strength.
4. Whether a zone retest may include a wick touch or must include a candle close inside the zone.
5. Exact candle-close versus intrabar entry timing.
6. Stop-loss buffer and zone invalidation rules.
7. Target formula and risk/reward ratio.
8. Trading-session, liquidity, spread, and brokerage filters.

Do not represent these unspecified details as rules taken from the video.

---

## 10. Strategy Summary

**BUY:** 6–7 green candles → first red pullback candle → support-zone retest → first green confirmation candle → BUY → stop-loss below support.

**SELL:** 6–7 red candles → first green pullback candle → resistance-zone retest → first red confirmation candle → SELL → stop-loss above resistance.

The central concept is to trade the resumption of momentum after a pullback, using the first confirmation candle at the retested zone.
