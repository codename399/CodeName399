# EMA calculation used by CodeName399

This note describes the production EMA behavior in the repository. There are two related but distinct calculations: a candle-based EMA used by the indicator engine, and a provisional tick EMA used for immediate live crossover detection. Do not treat the diagnostic EMA variants as production behavior.

## 1. EMA formula and seed

For period `N`, the smoothing factor is:

```text
alpha = 2 / (N + 1)
```

The first close in the supplied history seeds the EMA. Each later close updates it recursively:

```text
EMA[0] = close[0]
EMA[i] = close[i] * alpha + EMA[i - 1] * (1 - alpha)
```

Equivalent form: `EMA[i] = alpha * close[i] + (1 - alpha) * EMA[i - 1]`.

The code uses decimal arithmetic. It does **not** SMA-seed the production candle EMA. If fewer than `N` closes are provided, the EMA calculation returns `0` (not ready).

## 2. Candle-based indicator EMA

The indicator engine calculates EMA9 and EMA21 separately for 1-minute and 5-minute candles:

- It treats the final candle in each candle list as live/forming and excludes that candle from indicator calculations.
- It takes the `Close` values from all preceding completed candles, in their supplied order.
- It applies the formula above, seeded from the first close in that available completed-candle history. The calculation does not impose a separate 50- or 100-candle lookback cap.
- The current EMA is calculated over all completed closes. The corresponding previous EMA is recalculated over those same closes except the latest completed close.
- The 1-minute crossover is considered only when there are at least **22 completed 1-minute candles**. (The EMA21 function itself needs 21 closes, but the crossover additionally requires enough history as defined by the engine.)

The candle-based bullish crossover condition is:

```text
previous EMA9 <= previous EMA21
AND current EMA9 > current EMA21
```

The engine also reports whether price is rising based on current price being greater than the previous completed 1-minute candle close. Other entry/trading checks occur elsewhere in the trading flow.

## 3. Live tick EMA and crossover

For immediate tick-level detection, the watchlist service derives a provisional EMA from each incoming tick's LTP and the last candle-based EMA captured as a fixed baseline for that symbol and trading date.

```text
alpha9  = 2 / (9 + 1)  = 0.2
alpha21 = 2 / (21 + 1) = 2 / 22

live EMA9  = tick LTP * alpha9  + baseline EMA9  * (1 - alpha9)
live EMA21 = tick LTP * alpha21 + baseline EMA21 * (1 - alpha21)
```

Important distinction: each tick is calculated from the **fixed candle-based baseline**, not recursively from the prior tick's EMA. The prior tick's calculated EMA values are retained only for crossover comparison. On the first tick of a trading date, the baseline itself is used as the prior value; when the date changes, the tick state is initialized again from the stock's current candle-based EMAs.

The live bullish tick crossover is:

```text
comparison EMA9 <= comparison EMA21
AND live EMA9 > live EMA21
```

For this live candidate path, the code additionally requires the stock not to be owned, positive day change, and the current tick price to be greater than the prior tick price. This is a signal/candidate condition, not a guarantee that an order will be placed; subsequent trading-flow checks still apply.

## 4. What not to mistake for the production method

`WatchlistService` contains EMA diagnostic variants for logging and comparison, including SMA-seeded and bounded-history alternatives. Those variants do not drive the trading decision. In particular, do not substitute an SMA seed, include the live candle in the candle-based indicator calculation, or recursively update the live tick EMA from the previous tick when describing current production behavior.

## 5. Source locations

- Candle-based calculation and crossover: `CodeName399.Kite.API/Application/Engine/IndicatorEngine.cs` (`Calculate`, `GetCompletedCandles`, and `CalculateEma`).
- Live tick EMA and crossover: `CodeName399.Kite.API/Application/Services/WatchlistService.cs` (tick update logic in `OnTick`/tick handling; method names may vary by repository revision).
- Diagnostic alternatives: `WatchlistService.LogEmaVariantsForTick`, `CalculateEmaFirstCloseSeed`, and `CalculateEmaSmaSeed`.

