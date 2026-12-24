# Quantum Lab-Style Momentum Strategy
## NSE Equity Intraday — Entry Strategy Specification

> **Important naming note:** This is a proposed, rules-based momentum strategy designed for the user's trading system. It is **not an authenticated copy of a proprietary "Quantum Lab" strategy**. No official Quantum Lab rulebook was available to verify. Treat all thresholds below as initial research parameters, not proven profitable settings.

## 1. Objective

Identify liquid NSE equity stocks showing strong, accelerating intraday buying pressure; wait for a short consolidation ("coil"); and enter only when price confirms a breakout in the direction of the higher-timeframe trend.

The strategy is long-only by default. Short entries can be added separately after independent testing.

Core sequence:

1. Select liquid, actively traded stocks.
2. Confirm broad-market direction.
3. Identify a strong stock outperforming the market.
4. Detect a tight consolidation after an upward impulse.
5. Buy only after a completed candle closes above the consolidation high with volume confirmation.
6. Place a protective stop beyond the consolidation low.
7. Exit on protective stop, momentum failure, or end-of-day square-off.

## 2. Timeframes

| Purpose | Timeframe |
|---|---:|
| Market direction | 15-minute |
| Trend and setup structure | 5-minute |
| Entry confirmation and execution | 1-minute |
| Live price/volume updates | WebSocket ticks |

Use completed candles for signal decisions. Do not treat an unfinished candle as a confirmed breakout.

## 3. Trading universe and stock selection

At the start of the session, load NSE equity instruments and exclude:
- Suspended or non-tradable instruments.
- Illiquid stocks and stocks with unreliable quotes.
- Stocks with a trading halt or abnormal feed state.
- Stocks whose spread or estimated execution cost is too large relative to the planned stop.

Build a candidate list using configurable liquidity limits. Rank candidates using:

- Traded value over the current session.
- Relative volume versus the same elapsed time on recent sessions, if reliable historical intraday volume is available.
- Percentage change from previous close.
- Short-horizon price return (for example, 5-minute and 15-minute).
- Relative strength versus Nifty 50 or the relevant sector index.

Do not rank only by percentage gain. A low-liquidity stock can show a large percentage move but be difficult to execute.

### Initial candidate filters (research defaults)

These are starting values to backtest, not universal rules:

- Minimum traded value: configurable.
- Maximum bid-ask spread: configurable; reject if spread is excessive relative to stop distance.
- Current price: configurable.
- Positive session return: required for long candidates.
- Stock 5-minute return: positive.
- Stock relative strength versus Nifty over the same lookback: positive.
- Relative volume: at least 1.5, only when comparable intraday volume history is available.

If relative-volume history is unavailable, mark it as unavailable; do not substitute zero or fabricate a value.

## 4. Market regime filter

Use the 15-minute Nifty 50 chart (and optionally the relevant sector index).

Long trades are allowed only when:
- The latest completed 15-minute candle closes above the previous completed 15-minute candle's close; and
- The index is not in a configured risk-off state, such as a sharp downside impulse or repeated lower lows.

A more robust implementation can compare the index's 15-minute return with its recent 15-minute returns. Keep the exact threshold configurable and validate it with historical data.

If market data is stale, missing, or inconsistent, do not open new positions.

## 5. Momentum impulse detection (5-minute)

A candidate must first show a meaningful upward impulse.

Define:

- `ImpulseReturn = (ImpulseEndClose - ImpulseStartClose) / ImpulseStartClose`
- `ImpulseRange = ImpulseHigh - ImpulseLow`
- `RecentMedianRange = median(TrueRange of the previous N completed 5-minute candles)`

An impulse is valid when:
1. ImpulseReturn is positive and exceeds a configurable minimum.
2. ImpulseRange is meaningfully larger than RecentMedianRange.
3. The move is supported by traded volume relative to recent comparable candles, when that data is available.
4. The move is not already excessively extended from the nearest reasonable stop location.

Use a configurable lookback (initial research value: 3 to 6 completed 5-minute candles). Avoid hardcoding a single threshold before backtesting across different price and volatility groups.

## 6. Tight-base / coil detection (5-minute)

After the impulse, wait for price to consolidate. Do not chase the first vertical candle.

For the latest `BaseCandles` completed 5-minute candles (initial research range: 2 to 5):

- `BaseHigh = maximum high`
- `BaseLow = minimum low`
- `BaseRangePct = (BaseHigh - BaseLow) / BaseLow * 100`
- `BaseVolume = sum(volume during base)`
- `ImpulseRangePct = (ImpulseHigh - ImpulseLow) / ImpulseLow * 100`

A valid coil should satisfy configurable rules such as:
- BaseRangePct is smaller than a configured fraction of ImpulseRangePct.
- The base does not retrace an excessive portion of the impulse.
- Price does not close below the impulse's structural support.
- Volume during the base is not expanding aggressively on down candles.

Suggested initial research rule: base range no greater than 50% of the preceding impulse range, and retracement no greater than 50% of the impulse. These values must be tested and may need volatility normalization.

Record `BaseHigh`, `BaseLow`, base start time, base end time, and the impulse reference.

## 7. Entry trigger (1-minute)

A buy signal is generated only after all higher-level conditions are valid.

### Required conditions

1. A valid 5-minute upward impulse exists.
2. A valid 5-minute tight base exists and has not been invalidated.
3. The latest completed 1-minute candle closes above `BaseHigh`.
4. Breakout candle close is above its open.
5. Breakout volume exceeds a configurable multiple of the median volume of recent completed 1-minute candles, if reliable volume is available.
6. Current spread and quote age are within configured limits.
7. The expected reward after all estimated charges is positive and meets the configured minimum.
8. The trade does not violate position, capital, daily-loss, or entry-cutoff limits.

### Entry price

Prefer a marketable limit order with a configurable maximum slippage from the breakout reference price. Do not blindly submit an unrestricted market order into a fast-moving breakout.

- `BreakoutReference = completed 1-minute candle close`
- `MaxEntryPrice = BreakoutReference * (1 + MaxSlippagePct / 100)`

If the live ask is above `MaxEntryPrice`, reject the entry rather than chasing.

The actual fill price, not the signal candle close, becomes the trade's entry price.

### No-lookahead rule

The strategy must not use the final high, low, close, or volume of a candle before that candle has completed. A breakout is confirmed only after the 1-minute candle-close event.

## 8. Stop-loss

Initial structural stop:

- `StructuralStop = BaseLow - StopBuffer`

`StopBuffer` should be a configurable tick/volatility buffer. Round the stop to the valid exchange tick size.

Reject the trade if:
- Stop distance is zero or invalid.
- Stop distance is greater than the configured maximum percentage.
- The quantity required by risk sizing is below the minimum tradable quantity.
- The expected net reward does not justify the risk and estimated costs.

The stop must be active immediately after entry confirmation. If the broker does not confirm the protective exit order, invoke the configured emergency-exit and retry/reconciliation procedure.

## 9. Quantity and risk sizing

Let:

- `AvailableFunds` = usable funds returned by the broker/account service.
- `RiskBudget` = allowed monetary risk for this trade.
- `EntryPrice` = actual average fill price.
- `StopPrice` = structural stop price.
- `EstimatedRoundTripCharges(q)` = estimated buy and sell charges for quantity `q`.
- `SlippageAllowance(q)` = estimated adverse execution cost.

Calculate the maximum quantity satisfying both capital and risk constraints:

`PerShareRisk = EntryPrice - StopPrice`

`RiskLimitedQty = floor(RiskBudget / (PerShareRisk + estimated per-share slippage))`

`CapitalLimitedQty = maximum quantity affordable using AvailableFunds and applicable intraday margin rules`

`Quantity = min(RiskLimitedQty, CapitalLimitedQty, MarketLiquidityQty, ConfiguredMaxQty)`

Then recalculate total risk including charges and slippage. If total risk exceeds `RiskBudget`, reduce quantity until it is within budget. If no valid quantity remains, reject the trade.

Do not assume leverage or margin availability; use the broker's current product-specific margin/funds response.

## 10. Net reward and charge validation

Use the application's broker-specific charge calculator. Include all applicable charges for the actual product, exchange, order type, turnover, and executed quantity, such as brokerage, STT, exchange transaction charges, GST, SEBI charges, stamp duty, and other applicable levies.

For a proposed exit price:

`GrossPnL = (ExpectedExitPrice - EntryPrice) * Quantity`

`NetPnL = GrossPnL - EstimatedRoundTripCharges - EstimatedSlippageCost`

`NetRewardRisk = NetPnL / EstimatedNetLossAtStop`

Reject a trade unless:
- Expected net reward is positive.
- Expected net reward/risk meets the configured minimum (initial research default: 1.5; test 1.5 and 2.0 separately).
- The expected move is large enough to cover costs with a safety margin.

Recalculate charges and realized P&L from actual fills when the position closes. Estimates must never be reported as actual charges.

## 11. Exit rules

Exit the full position when the first applicable rule occurs:

1. Protective stop is hit.
2. A completed 1-minute candle closes back below `BaseHigh` and the configured breakout-failure rule is met.
3. Price breaks the most recent confirmed 1-minute higher low by the configured buffer (optional trailing structure exit).
4. The configured maximum holding time is reached without sufficient progress.
5. Intraday square-off cutoff is reached.
6. Broker, feed, or risk controls require an emergency exit.

Optional trailing stop:
- Activate only after unrealized profit reaches a configurable threshold.
- Trail below confirmed 1-minute higher lows or another tested structural rule.
- Never widen the stop.
- Do not enable until separately backtested.

Avoid adding a fixed target by default. Evaluate a tested trailing/structure exit against fixed reward multiples in backtesting.

## 12. Re-entry and duplicate-signal prevention

- Only one open position per symbol unless pyramiding is explicitly enabled and tested.
- Do not submit duplicate orders for the same breakout candle.
- After a stop-out, require a fresh impulse and a newly formed base before re-entry.
- Do not re-enter merely because price crosses the old breakout level again.
- Enforce configured maximum concurrent positions and maximum trades per day.

## 13. Angel One WebSocket and candle data requirements

Use Angel One WebSocket ticks as the live data source.

For each subscribed instrument, maintain:
- Last traded price and exchange timestamp.
- Cumulative traded volume, if supplied reliably.
- Best bid/ask and quantities, only if the subscribed feed mode actually supplies them.
- Tick receipt timestamp and feed-health status.

### Volume handling

Determine whether the provider field is cumulative day volume or per-tick traded quantity. Do not sum cumulative day volume on every tick; that would double-count volume.

For each 1-minute candle:
- Open = first valid tick price.
- High = maximum tick price.
- Low = minimum tick price.
- Close = last valid tick price.
- Volume = difference in cumulative volume between candle boundaries, if cumulative volume is available and monotonic.
- Validate resets, missing ticks, out-of-order ticks, and reconnects.

Persist completed candles to the configured candle storage path. Build 5-minute and 15-minute candles from completed 1-minute candles or from a consistent tick aggregation process. Do not mix candle sources or time boundaries.

All internal timestamps and logs should use `Asia/Kolkata` (IST), while preserving the original exchange timestamp where available.

### Candle-close processing

Run the strategy once per actual candle close:
1. Finalize and persist the candle.
2. Update the relevant timeframe series.
3. Recompute stock ranking and setup state.
4. Evaluate entry/exit conditions.
5. Submit an order only if all checks pass.

Do not call the entry logic on every random tick as if a candle had closed.

## 14. Suggested service responsibilities

Keep responsibilities separated:

- `MarketService`: orchestration, subscriptions, candle-close scheduling, and strategy lifecycle.
- `CandleBuilder`: build, validate, and persist candles from live ticks.
- `MomentumScannerService`: rank liquid stocks and detect momentum candidates.
- `MomentumSetupEvaluator`: impulse and coil detection.
- `MomentumEntryEvaluator`: completed-candle breakout confirmation.
- `PositionSizingService`: risk-, funds-, and liquidity-constrained quantity.
- `BrokerChargeCalculator`: estimated and realized charges.
- `OrderExecutionService`: place, modify, cancel, and reconcile orders.
- `RiskManagementService`: position limits, daily loss limits, stop monitoring, and emergency controls.
- `TradeRepository`: persist entry, fills, stop, exit, charges, and strategy decision metadata.

Keep configuration/repository classes focused on persistence operations; do not mix market scanning logic into repositories.

## 15. Suggested configuration

All thresholds should be configurable and versioned with each trade.

```json
{
  "MomentumStrategy": {
    "Enabled": false,
    "PaperTrading": true,
    "LongOnly": true,
    "MarketTrendTimeframe": "15m",
    "SetupTimeframe": "5m",
    "EntryTimeframe": "1m",
    "ImpulseLookbackCandles": 4,
    "BaseCandlesMin": 2,
    "BaseCandlesMax": 5,
    "MaxBaseToImpulseRangeRatio": 0.5,
    "MaxImpulseRetracementRatio": 0.5,
    "MinimumRelativeVolume": 1.5,
    "RequireVolumeConfirmation": true,
    "MaximumSpreadPercent": 0.10,
    "MaximumEntrySlippagePercent": 0.05,
    "MinimumNetRewardRisk": 1.5,
    "RiskPerTradePercent": 0.5,
    "MaximumOpenPositions": 1,
    "MaximumTradesPerDay": 1,
    "EnableTrailingStop": false,
    "ForceIntradaySquareOff": true
  }
}
```

These are illustrative starting values. Confirm the exact meaning and units of every setting in code. In particular, volume ratios require comparable historical intraday data. Do not enable live auto-trading merely by changing this configuration.

## 16. Rejection reasons and logging

Every rejected candidate must have a machine-readable reason, for example:

- `MARKET_TREND_NOT_CONFIRMED`
- `INSUFFICIENT_LIQUIDITY`
- `SPREAD_TOO_WIDE`
- `STALE_MARKET_DATA`
- `NO_VALID_IMPULSE`
- `NO_VALID_BASE`
- `BASE_INVALIDATED`
- `BREAKOUT_NOT_CONFIRMED`
- `VOLUME_CONFIRMATION_FAILED`
- `ENTRY_PRICE_TOO_EXTENDED`
- `SLIPPAGE_LIMIT_EXCEEDED`
- `STOP_DISTANCE_TOO_LARGE`
- `INSUFFICIENT_FUNDS`
- `RISK_LIMIT_EXCEEDED`
- `NET_REWARD_TOO_LOW`
- `MAX_POSITIONS_REACHED`
- `DAILY_TRADE_LIMIT_REACHED`
- `ENTRY_CUTOFF_REACHED`

Log for every evaluation:
- Symbol, exchange, IST timestamp, timeframe and candle identifiers.
- Impulse/base boundaries and measured values.
- Breakout close and volume comparison.
- Bid/ask, spread, quote age, and proposed limit price.
- Stop price, quantity, funds, estimated charges, and net reward/risk.
- Decision and rejection reason.
- Order request, broker order ID, fills, average price, actual charges, and exit reason.

Never log credentials, API keys, auth tokens, or other secrets.

## 17. Backtesting and validation

Before live deployment:

1. Use point-in-time NSE universe data, including delisted/suspended symbols where possible, to reduce survivorship bias.
2. Use timestamped intraday candles and realistic spreads, slippage, brokerage, taxes, and partial fills.
3. Generate signals only after candle completion.
4. Prevent look-ahead bias in volume comparisons and market regime calculations.
5. Split data chronologically into development, validation, and out-of-sample periods.
6. Test across different market regimes, sectors, price bands, and volatility conditions.
7. Compare variants for impulse length, base length, volume threshold, stop buffer, and exit method.
8. Report net expectancy, profit factor, average win/loss, maximum drawdown, trade count, exposure, slippage, and costs.
9. Paper trade and reconcile broker fills/charges before considering live orders.

Do not optimize only for win rate. A high win rate can still lose money after costs or when average losses exceed average wins.

## 18. Acceptance criteria

The implementation is ready for paper-trading evaluation only when:

- Signals are reproducible from stored candles.
- No incomplete candle can trigger an entry.
- Candle volume is not double-counted.
- Stale or inconsistent feed data blocks new entries.
- Every entry has a validated stop and risk-sized quantity.
- Estimated charges are included before entry and actual charges reconciled after exit.
- Partial fills, rejected orders, reconnects, and restart recovery are handled.
- Duplicate entries are prevented.
- All decisions have auditable logs.
- Backtest and paper-trading results are reviewed; no profitability is assumed.

## 19. Strategy summary

**Trade the continuation, not the initial spike.**

`Liquid Stock → Relative Strength → 15m Market Alignment → 5m Impulse → 5m Tight Base → 1m Confirmed Close Above Base High → Risk/Cost Validation → Entry → Structural Stop / Momentum Exit`

This is a research specification, not a promise of returns or a recommendation to trade. Keep auto-trading disabled until the strategy has passed backtesting and paper-trading validation.
