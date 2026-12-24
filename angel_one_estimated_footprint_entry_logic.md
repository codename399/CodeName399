# Angel One Estimated Footprint Entry Logic
## NSE Equity Intraday — Implementation Specification

## 1. Objective

Implement a long-entry signal engine for NSE cash-equity intraday trading using **Angel One SmartAPI WebSocket data only**.

The engine must use available Angel One market-data fields to estimate order flow and identify potential buying pressure, absorption, and upward price confirmation.

**Important data limitation:** Standard Angel One WebSocket packets do not provide a guaranteed complete stream of every individual executed trade with an aggressor-side (buyer-initiated/seller-initiated) flag. Therefore, this implementation must be described as an **Estimated Footprint / Order-Flow Engine**, not an exchange-exact footprint engine. Never present inferred buy/sell volume or delta as directly observed facts.

This document covers entry logic only. It does not define a prediction model, virtual trading, portfolio management, or a complete exit strategy.

---

## 2. Scope and constraints

- Market: NSE cash equities.
- Data provider: Angel One SmartAPI only.
- Market-data transport: Existing Angel One WebSocket connection.
- Subscription mode: Snap Quote mode where supported for the instrument.
- Candidate universe: 10–20 liquid, actively traded stocks selected by the existing stock scanner.
- Primary footprint interval: 1 minute.
- Price-structure confirmation interval: 5 minutes.
- Trade direction: Long entries only.
- Use existing MarketService / CommonService architecture where possible.
- Reuse the existing WebSocket connection. Do not create a second connection for the footprint engine.
- Do not use a separate historical-data provider or external market-data feed.
- Do not enable prediction-model or virtual-trading functionality.
- Initially evaluate signals in paper trading before enabling live orders.

---

## 3. Angel One data fields

Subscribe to the required instrument tokens using the supported Snap Quote mode. Parse and retain the fields actually present in the current SmartAPI packet schema, such as:

- Last traded price (LTP).
- Last traded quantity (LTQ), if supplied.
- Cumulative volume traded for the day.
- Exchange timestamp, where supplied.
- Total buy quantity.
- Total sell quantity.
- Five-level bid depth: price, quantity and order count, where supplied.
- Five-level ask depth: price, quantity and order count, where supplied.

Do not assume every field is present in every packet. Validate the current SmartAPI schema and instrument support before implementation.

### 3.1 Data classification

Classify each field as one of:

1. **Observed:** Directly received from the WebSocket packet.
2. **Derived:** Calculated deterministically from observed fields.
3. **Estimated:** Inferred using a documented heuristic.
4. **Unavailable:** Cannot be reliably calculated from the available feed.

Persist this classification in code documentation and logs. Do not label an estimated metric as actual executed bid/ask volume.

---

## 4. Tick ingestion and normalization

Create a normalized market-data event containing:

- Instrument token.
- Exchange.
- Exchange timestamp, if available.
- Local receive timestamp.
- LTP.
- LTQ, if available.
- Cumulative day volume.
- Total buy quantity.
- Total sell quantity.
- Bid depth levels.
- Ask depth levels.
- Raw packet reference or diagnostic payload when appropriate.

### 4.1 Validation

Reject or quarantine packets when:

- Instrument token is unknown.
- LTP is zero, negative, invalid or outside reasonable instrument bounds.
- Timestamp is invalid or clearly stale.
- Depth contains invalid prices or negative quantities.
- Packet is a duplicate that would cause double counting.

Do not silently discard data-quality failures. Record a reason and increment a diagnostic counter.

### 4.2 Ordering and duplicate handling

- Prefer exchange timestamps for event ordering when available.
- Retain local receive timestamps for latency diagnostics.
- Handle out-of-order packets.
- Do not assume each WebSocket packet represents a unique trade.
- Do not add LTQ from repeated or duplicate packets.
- Maintain a sequence or deduplication strategy only if the feed supplies a suitable identifier. Do not invent a unique trade ID from fields that are not unique.

---

## 5. Cumulative-volume handling

Cumulative day volume is a running total. It must not be summed on every packet.

For consecutive valid observations:

`volumeDelta = currentCumulativeVolume - previousCumulativeVolume`

Rules:

- If `volumeDelta > 0`, record the newly reported aggregate volume increment.
- If `volumeDelta == 0`, no new cumulative volume has been reported.
- If `volumeDelta < 0`, treat it as a reset, session transition, correction or data discontinuity. Reinitialize the baseline and do not count the negative value as traded volume.
- On reconnect, establish a fresh baseline. Do not count the gap as newly observed volume unless the data source makes the missing interval recoverable.
- Do not allocate an aggregate volume increment across prices unless the packet provides enough information to do so.

**Critical limitation:** A cumulative-volume difference does not reveal the exact prices at which the added volume traded. It cannot, by itself, build an exact price-level footprint.

---

## 6. Price-level volume aggregation

A true footprint requires executed volume at each traded price. Standard quote packets may not provide a complete trade-by-trade stream.

Implement two explicit modes:

### Mode A — Observed price-level volume

Use only when a packet contains a trustworthy trade price and unique trade quantity that can be attributed to that execution.

- Aggregate the observed execution quantity by exact traded price and minute.
- Deduplicate only where a reliable identifier exists.
- Label the result `ObservedTradeVolumeByPrice`.
- If unique execution attribution is not possible, do not claim this mode is active.

### Mode B — Estimated price activity

When only LTP, cumulative volume and depth snapshots are available:

- Store LTP observations and cumulative-volume increments separately.
- Record price changes and the time of each observation.
- Do not assign the entire cumulative-volume increment to the current LTP as though all shares traded there.
- Do not fabricate bid-volume and ask-volume ladders.
- Use depth and price response as separate order-flow proxies.
- Label all derived signals as estimates.

The application must expose which mode is active for each instrument.

---

## 7. Estimated aggressive buying and selling

If a reliable individual trade stream with price and quantity is available, classify aggressor side only using a documented, tested quote/trade classification method.

If such data is not available, use an explicitly estimated pressure proxy:

- Compare LTP changes with the previous valid LTP.
- Compare LTP with contemporaneous best bid and best ask, if timestamps are sufficiently aligned.
- Observe changes in displayed depth.
- Keep price-direction observations separate from actual executed buy/sell volume.

Possible heuristic:

- LTP moving upward and trading at/near the ask may indicate estimated buyer aggression.
- LTP moving downward and trading at/near the bid may indicate estimated seller aggression.
- Midpoint or ambiguous trades should remain unclassified.
- Stale or unsynchronized quotes must not be used for classification.

Do not infer exact buyer-initiated or seller-initiated quantities from a price-direction heuristic.

If the required synchronized trade and quote data is unavailable, use `EstimatedBuyPressure` and `EstimatedSellPressure`, not `AskVolume` and `BidVolume`.

---

## 8. One-minute aggregation

For each instrument, build one-minute records containing:

- Open, high, low and close from received LTP observations.
- First and last valid timestamps.
- Observed volume increment, if safely attributable to the interval.
- Observed price-level execution volume, if available.
- Estimated buying-pressure observations.
- Estimated selling-pressure observations.
- Bid and ask depth snapshots.
- Data-quality flags.
- Feed mode: observed or estimated.

A minute is complete only after its interval ends and the next interval begins, or after a controlled finalization mechanism confirms the interval is closed.

Do not process the same completed candle more than once.

Do not fabricate OHLC or volume for intervals with missing data. Mark incomplete intervals and exclude them from signals that require complete data.

---

## 9. Five-minute price structure

Aggregate valid one-minute price observations into five-minute candles.

For a long-entry candidate, require:

1. The latest completed five-minute candle has a bullish close (`close > open`), or a separately configured bullish structure condition is met.
2. Price is not making a clear lower-low breakdown.
3. The proposed entry trigger is above a meaningful recent one-minute or five-minute reference high.
4. The reference high is calculated only from completed candles.

Keep the price-structure check independent of footprint estimates.

---

## 10. Order-flow metrics

Calculate only metrics supported by the active data mode.

### 10.1 Delta

Only calculate true delta when actual aggressor-side executed quantities are available:

`Delta = AggressiveBuyVolume - AggressiveSellVolume`

`DeltaPercent = 100 * Delta / (AggressiveBuyVolume + AggressiveSellVolume)`

If total classified volume is zero, delta percentage is unavailable.

If aggressor side is inferred, name the fields `EstimatedDelta` and `EstimatedDeltaPercent`. Include the classification method and confidence/data-quality status.

### 10.2 Cumulative volume delta (CVD)

When reliable aggressor-side quantities are available:

`CVD(t) = CVD(t-1) + Delta(t)`

When using inferred classifications, label it `EstimatedCVD`. Reset or segment it at the start of each trading session. Do not silently bridge missing data.

### 10.3 Depth imbalance

For the selected depth levels:

`BidDepth = sum(bid quantity across selected levels)`

`AskDepth = sum(ask quantity across selected levels)`

`DepthImbalance = (BidDepth - AskDepth) / (BidDepth + AskDepth)`

If total depth is zero, the metric is unavailable.

Depth imbalance measures displayed resting liquidity. It is **not** executed buying/selling volume and must not be substituted for footprint delta.

Use synchronized, fresh depth snapshots. Exclude stale or crossed/invalid books.

### 10.4 Stacked imbalance

Calculate stacked imbalance only if actual bid/ask executed volume by price is available.

For each price level, compare ask-side executed volume with the appropriate adjacent bid-side executed volume, following one consistent footprint convention.

An illustrative starting threshold is a ratio of at least 3:1 across at least three consecutive price levels, subject to minimum-volume filters.

Do not calculate or display stacked executed-volume imbalance from resting order-book quantities. If only depth is available, use a separately named `StackedDepthPressure` proxy and do not call it footprint imbalance.

### 10.5 Absorption proxy

Absorption cannot be proven from a single depth snapshot. Treat it as a multi-observation estimate.

Potential buyer-absorption evidence:

- Meaningful estimated or observed aggressive selling.
- Price remains within a narrow range or fails to make a meaningful lower low.
- Bid liquidity persists or replenishes across multiple fresh observations.
- Price subsequently reclaims or breaks above the absorption-zone high.

Use a normalized price movement measure, for example:

`PriceMovementInTicks = (ZoneHigh - ZoneLow) / TickSize`

Build a configurable absorption score from:
- Selling-pressure evidence.
- Price resistance to moving lower.
- Repeated bid replenishment, if reliably observable.
- Subsequent upward price confirmation.

Do not divide volume by raw price movement without tick-size normalization and safeguards. Do not claim hidden liquidity or iceberg orders unless directly supported by the feed.

---

## 11. Long-entry logic

The engine should return one of three states:

- `BUY_CANDIDATE`
- `WAIT`
- `REJECT`

A long candidate should require all mandatory data-quality and market-structure checks.

### 11.1 Mandatory preconditions

- Instrument is an eligible NSE equity.
- WebSocket is connected and data is fresh.
- Required fields for the selected calculation mode are available.
- Current one-minute interval is valid.
- Five-minute price structure is bullish or meets the configured bullish structure rule.
- Spread is within the configured maximum.
- No invalid, stale or crossed depth snapshot is being used.
- No existing position or pending entry exists for the instrument, unless the existing position rules explicitly allow it.
- Trading session and entry cutoff rules are satisfied by the existing trading system.

### 11.2 Buying-pressure confirmation

Use the strongest available data mode:

**If actual classified trades are available:**
- Delta percentage is positive and exceeds a configurable threshold.
- Buying imbalance is present, where price-level execution data supports it.
- CVD is rising over the configured observation window.

**If only estimated order-flow data is available:**
- Estimated buying pressure exceeds estimated selling pressure.
- LTP shows upward progress.
- Depth imbalance is positive and persistent across multiple fresh observations.
- Do not require or pretend to have true delta or stacked footprint imbalance.

Initial thresholds such as `DeltaPercent > 20%` or imbalance ratio `>= 3:1` are research parameters only. They are not validated defaults and must be configurable.

### 11.3 Absorption and breakout confirmation

Where buyer absorption is detected:

1. Record the absorption-zone low and high.
2. Wait for price to reclaim or break above the zone high.
3. Require fresh positive buying-pressure evidence.
4. Enter only after the configured breakout confirmation, not merely because absorption is suspected.

An absorption signal without upward price confirmation must remain `WAIT`.

### 11.4 Entry trigger

A possible trigger is:

`EntryTriggerPrice = AbsorptionZoneHigh + TickSize`

or, when no absorption zone exists:

`EntryTriggerPrice = PreviousCompleted1MinuteHigh + TickSize`

Use the exchange tick size for the instrument. Do not use a hard-coded tick size.

The trigger must be confirmed by a fresh LTP or an appropriate executable quote, according to the existing order execution rules. Account for spread, slippage and price movement between signal and order placement.

Do not place an order solely because a candle closed above a trigger if the price has already moved too far from the intended entry.

---

## 12. Signal scoring (optional)

A score can rank candidates, but it must not override mandatory data-quality or price-confirmation requirements.

Possible score components:

- Positive order-flow pressure.
- Persistence of positive depth imbalance.
- Rising estimated or actual CVD.
- Strength of absorption evidence.
- Breakout quality.
- Five-minute price structure.
- Spread and liquidity quality.

Normalize components to comparable scales before combining them. Keep unavailable metrics out of the score rather than treating them as zero or fabricating values.

Log each component, its source classification (observed/derived/estimated), and its contribution to the final score.

---

## 13. State management

Maintain per-instrument state:

- Latest normalized tick.
- Previous cumulative-volume observation.
- Current one-minute aggregate.
- Completed one-minute aggregates.
- Current five-minute aggregate.
- Recent LTP observations.
- Recent valid depth snapshots.
- Price-level execution aggregates, only if supported.
- Estimated pressure observations.
- Absorption-zone state.
- Entry-trigger state.
- Data-quality and reconnect state.
- Last processed candle timestamp.
- Last emitted signal timestamp.

Prevent duplicate signals for the same instrument and candle.

On reconnect:
- Mark the data stream as recovering.
- Re-establish cumulative-volume baselines.
- Wait for enough fresh observations to rebuild valid metrics.
- Do not use stale pre-disconnect depth as current evidence.
- Do not create synthetic ticks for the disconnected period.

---

## 14. Suggested components

Fit these into the existing project rather than duplicating existing services:

### `AngelOneMarketDataService`
- Own or reuse the existing Angel One WebSocket connection.
- Subscribe/unsubscribe instrument tokens.
- Normalize packets and publish market-data events.
- Track connection and data freshness.

### `TickProcessor`
- Validate and normalize packets.
- Handle duplicates and out-of-order observations.
- Track cumulative-volume changes correctly.

### `FootprintBuilder`
- Build one-minute price and volume aggregates.
- Build price-level execution volume only when actual executions can be attributed.
- Maintain explicit observed/estimated modes.

### `OrderFlowCalculator`
- Calculate depth imbalance.
- Calculate actual or estimated delta/CVD only when supported.
- Calculate pressure and absorption proxies.

### `FootprintScanner`
- Apply data-quality checks.
- Apply five-minute structure confirmation.
- Evaluate buying pressure, absorption and breakout.
- Emit `BUY_CANDIDATE`, `WAIT` or `REJECT` with reasons.

### Existing trade execution service
- Reuse existing quantity, charges, balance and order-placement logic.
- Do not duplicate order execution or position persistence inside the footprint calculator.

---

## 15. Logging and diagnostics

For every evaluated instrument and completed one-minute interval, log:

- Instrument token and symbol.
- Candle timestamp in `Asia/Kolkata`.
- LTP OHLC.
- Cumulative-volume baseline and increment.
- Depth totals and depth imbalance.
- Actual or estimated buying/selling pressure.
- Delta/CVD only when supported, with the estimated/actual label.
- Absorption score and zone.
- Five-minute structure result.
- Data freshness and quality flags.
- Entry state and exact reason.
- Rejection reason when applicable.

Example:

```text
[IST] SYMBOL=ABC
DATA_MODE=ESTIMATED
LTP=250.20
CUM_VOLUME_DELTA=1200
DEPTH_IMBALANCE=0.31
ESTIMATED_BUY_PRESSURE=HIGH
ESTIMATED_SELL_PRESSURE=LOW
TRUE_DELTA=UNAVAILABLE
ABSORPTION=CONFIRMED_BY_PRICE_RESPONSE
M5_STRUCTURE=BULLISH
ENTRY_STATE=BUY_CANDIDATE
REASON=BUY_PRESSURE_AND_BREAKOUT_CONFIRMED
```

Never log `TRUE_DELTA` as a numeric value when the feed does not support reliable aggressor-side execution classification.

---

## 16. Testing requirements

Test at minimum:

1. Repeated cumulative-volume values do not create duplicate volume.
2. Cumulative-volume reset does not create negative or artificial volume.
3. Reconnect does not double-count the cumulative-volume baseline.
4. Duplicate and out-of-order packets are handled safely.
5. Missing LTQ does not cause fabricated trade quantities.
6. Depth imbalance is unavailable when depth is missing or stale.
7. Depth imbalance is never labelled executed-volume delta.
8. Stacked footprint imbalance is disabled without actual price-level bid/ask executions.
9. Absorption alone does not trigger an entry.
10. Breakout confirmation is required after an absorption zone.
11. Incomplete one-minute candles cannot trigger a candle-close signal.
12. Five-minute confirmation uses completed candles only.
13. Duplicate entry signals are suppressed.
14. Wide spreads and stale market data reject entries.
15. All timestamps are logged in IST while retaining source timestamps for diagnostics.

Before live deployment, evaluate the estimated signals against recorded SmartAPI packets and manually inspect representative sessions. Measure signal frequency, slippage, false breakouts and net outcomes after applicable charges. Do not assume the illustrative thresholds are profitable.

---

## 17. Acceptance criteria

Implementation is complete when:

- The existing Angel One WebSocket connection supplies the required market data.
- No second market-data provider is used.
- No duplicate WebSocket connection is introduced unnecessarily.
- One-minute and five-minute aggregates are correct and deduplicated.
- Observed, derived, estimated and unavailable data are clearly distinguished.
- No exact bid/ask execution volume, delta or stacked footprint is fabricated.
- Long-entry candidates require fresh data and price confirmation.
- Every signal includes an auditable explanation.
- The engine can run in paper evaluation without enabling virtual trading or a prediction model.
- Existing trade execution, charges, quantity and persistence services are reused.

## 18. Non-negotiable implementation rules

1. Do not treat total buy quantity and total sell quantity as executed buy and sell volume. They represent displayed/aggregate order-book quantities.
2. Do not treat LTQ as a complete trade-by-trade feed unless the current packet semantics and delivery behaviour prove that interpretation.
3. Do not assign cumulative-volume increments to the latest LTP as exact price-level volume.
4. Do not call depth imbalance delta.
5. Do not claim exact absorption, hidden orders or iceberg detection from ordinary snapshots.
6. Do not generate a buy signal from positive pressure alone; require price confirmation.
7. Do not use stale or missing data to satisfy entry conditions.
8. Keep all thresholds configurable and validate them empirically.
9. Use Angel One SmartAPI only for market data.
10. Keep the implementation focused on entry logic; use the existing execution and risk-management components.
