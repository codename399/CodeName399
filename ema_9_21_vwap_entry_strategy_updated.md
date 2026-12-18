# EMA 9/21 + VWAP Intraday Entry Strategy

## Objective

Avoid chasing a move after it has already happened. An EMA crossover is a signal to inspect, not an automatic buy. Use the session VWAP to judge whether the crossover is occurring near the volume-weighted average price or whether price has already moved too far away.

## Indicators

Apply these indicators to the same chart timeframe:

- **EMA 9** — calculated on candle close prices.
- **EMA 21** — calculated on candle close prices. This replaces EMA 20 from the source video.
- **Session VWAP** — volume-weighted average price for the current trading session.

The source video demonstrates the setup on a **5-minute chart**. Keep the timeframe configurable if the strategy is used on other intervals.

## Long-entry logic

Evaluate the setup only after a candle has closed.

1. Detect a bullish EMA crossover:
   - On the previous completed candle: `EMA9 <= EMA21`.
   - On the latest completed candle: `EMA9 > EMA21`.
2. Read the latest completed candle's close price and the session VWAP.
3. Calculate the signed distance between price and VWAP:
   - `signedVwapDistance = closePrice - sessionVWAP`
   - Positive value: price is above VWAP.
   - Negative value: price is below VWAP.
4. Calculate the absolute distance for the proximity check:
   - `vwapDistance = abs(signedVwapDistance)`
5. **Allow a long entry only when the bullish EMA 9/21 crossover occurs within the configured VWAP-proximity threshold, whether price is above or below VWAP.**
6. Reject the entry when the absolute distance exceeds the threshold. Do not chase the move merely because the EMA crossover is visible.

### Important implementation note: VWAP proximity

The video illustrates a crossover with price approximately **2 price units** from VWAP as a near-VWAP example, and another approximately **14 price units** away as an extended example. These are illustrations, not universal thresholds.

Do not hardcode `2` as a rule for every instrument. Implement VWAP proximity as a configurable threshold, preferably supporting either:
- an absolute price-distance threshold; or
- a percentage distance from VWAP.

The threshold must be configured appropriately for the instrument and timeframe before live use. Until configured, the strategy should not silently assume a universal threshold.

**Both sides of VWAP are valid for the proximity check.** For example, if the configured threshold is 2 price units, a signed distance of `+1.5` and `-1.5` both pass the distance filter, while `+3` and `-3` both fail. Do not reject a setup solely because price is below VWAP; use the absolute distance to determine proximity.

## Why the VWAP filter is used

- An EMA crossover can appear after much of the price move has already occurred.
- EMA values are derived from price and do not incorporate traded volume.
- VWAP incorporates both price and volume and provides a session reference.
- A crossover close to VWAP may offer a less extended entry than buying after price has moved far away from VWAP.

VWAP proximity is a filter against chasing an extended move; it does not guarantee that the trade will be profitable.

## Pseudocode

```text
onCompletedCandle(candle):
    previous = previousCompletedCandle()

    bullishCross =
        previous.EMA9 <= previous.EMA21
        AND candle.EMA9 > candle.EMA21

    IF NOT bullishCross:
        return NO_ENTRY

    signedVwapDistance = candle.close - candle.sessionVWAP
    vwapDistance = abs(signedVwapDistance)

    IF vwapDistance > configuredVwapProximityThreshold:
        return REJECT_ENTRY_EXTENDED_FROM_VWAP

    return LONG_ENTRY
```

The configured threshold may be an absolute price distance or a percentage of VWAP. Apply it to the absolute distance, so positive and negative signed distances are treated symmetrically. Do not invent a default threshold.

## Required safeguards

- Use completed candles for crossover detection; do not trigger on an intrabar crossover that disappears before candle close.
- Calculate EMA 9, EMA 21, and session VWAP consistently from the same candle series and session definition.
- Reset session VWAP at the start of each trading session.
- Avoid duplicate entries for the same crossover/candle.
- Log the candle timestamp, close, EMA 9, EMA 21, VWAP, signed VWAP distance, absolute VWAP distance, configured threshold, and entry/rejection reason.
- Record whether an entry was rejected because price was too far from VWAP.

## Exit logic

The source video explains the entry filter but does **not** define a complete exit rule, stop-loss, target, or position-sizing method. Do not infer these from this document. Keep exits and risk management as separately specified strategy components.

## Source-to-implementation change

The source video displays **EMA 9 and EMA 20**. For this implementation, use **EMA 9 and EMA 21** instead. All other concepts above are derived from the video's EMA-crossover, VWAP, and avoid-chasing discussion.
