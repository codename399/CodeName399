# Mathematical Stock Prediction Engine

## Complete Algorithm and Implementation Specification

**Objective:** Build a hybrid mathematical and statistical intraday
engine that identifies rising stocks and enters only when the estimated
opportunity has a sufficiently high probability of reaching at least
**0.10% net profit after all trading charges and estimated execution
costs**.

The engine is initially long-only and must not rely on traditional
technical indicators such as EMA, RSI, VWAP, MACD or moving-average
crossovers. It uses raw OHLCV data, price structure, mathematical
features, statistical learning and execution-aware profitability
calculations.

> All thresholds in this document are initial research parameters, not
> proven optimal values or guaranteed trading outcomes. Validate them
> using chronological out-of-sample testing and paper trading.

------------------------------------------------------------------------

# 1. System Architecture

The engine consists of these stages:

1.  **Market Data Processor:** Receives live ticks, builds one-minute
    candles, maintains completed one-minute and five-minute candles, and
    captures bid/ask prices and quantities where available.
2.  **Mathematical Feature Engine:** Calculates direction, acceleration,
    price structure, candle pressure, volume participation, volatility,
    efficiency and pullback/recovery features.
3.  **Mathematical Prediction Engine:** Fits a short-horizon price
    trajectory and estimates forecast uncertainty.
4.  **Statistical Prediction Engine:** Learns from historical situations
    and predicts the probability that a net-profit target is reached
    before a protective stop.
5.  **Probability Calibration Engine:** Calibrates predictions using
    out-of-sample observations.
6.  **Profitability and Liquidity Engine:** Calculates charges,
    slippage, target price, executable quantity, expected net return and
    reward/risk.
7.  **Stock Ranking and Trade Decision Engine:** Ranks eligible stocks
    and returns `BUY`, `WAIT` or `REJECT`.
8.  **Trade Exit Manager:** Monitors protective stops, target, structure
    failure, probability deterioration and time expiration.
9.  **Offline Model Training Service:** Trains and validates models
    outside the live trading path and publishes versioned models for
    inference.

------------------------------------------------------------------------

# 2. Market Data Requirements

For each stock, maintain:

  Data                            Purpose
  ------------------------------- --------------------------------------
  Open                            Candle starting price
  High                            Maximum traded price
  Low                             Minimum traded price
  Close                           Candle closing price
  Volume                          Traded volume
  Bid price and quantity          Execution estimate
  Ask price and quantity          Execution estimate
  Timestamp                       Candle sequencing and data freshness
  Trade/tick data, if available   Execution and intrabar ordering

Initial observation windows:

-   Last 20 completed one-minute candles.
-   Last 5 completed five-minute candles.
-   Live ticks for execution and current market monitoring.

Use only information available at the decision timestamp. Do not use
incomplete candles as completed historical observations. Live
partial-candle features may be used only if the model was trained with
equivalent point-in-time features.

Reject stale, missing, invalid or out-of-sequence market data.

------------------------------------------------------------------------

# 3. Mathematical Feature Engine

## 3.1 Price Direction

For a lookback of `n` candles:

\[ R_n = `\frac{C_t-C_{t-n}}{C_{t-n}}`{=tex}`\times100`{=tex} \]

Calculate `R3`, `R5`, `R10` and `R20`, representing returns over the
corresponding number of candles.

Initial direction filters:

\[ R_5 \> 0,`\qquad `{=tex}R\_{10} \> 0 \]

These are candidate filters to validate, not permanent assumptions. Use
consistent units throughout implementation: either percentage points or
decimal returns.

## 3.2 Price Acceleration

One-candle return:

\[ r_t=`\frac{C_t-C_{t-1}}{C_{t-1}}`{=tex} \]

Acceleration:

\[ a_t=r_t-r\_{t-1} \]

Average recent acceleration:

\[ A_3=`\frac{a_t+a_{t-1}+a_{t-2}}{3}`{=tex} \]

Positive acceleration means recent returns are increasing. Negative
acceleration may indicate deceleration or weakening movement.

Calculate acceleration from completed candles for reproducible
historical training.

## 3.3 Price Structure

Identify confirmed swing highs and lows.

A swing high at candle `t` is confirmed when:

\[ H_t\>H\_{t-1},H\_{t-2} \]

and:

\[ H_t\>H\_{t+1},H\_{t+2} \]

A swing low uses the opposite inequalities.

A pivot is not available until the required future confirmation candles
have closed. Historical features must respect that delay; do not
backdate pivot availability.

Count higher-high and higher-low transitions:

-   `HHCount`: number of higher-high transitions.
-   `HLCount`: number of higher-low transitions.
-   `N`: number of comparable swing transitions.

Define:

\[ StructureScore= `\frac{HHCount+HLCount}{2N}`{=tex}`\times100`{=tex}
\]

If `N = 0`, mark the score unavailable rather than dividing by zero.
Initial candidate threshold: 60.

## 3.4 Candle Pressure

Close-location value:

\[ CLV_t=`\frac{2C_t-H_t-L_t}{H_t-L_t}`{=tex} \]

Interpretation:

-   `+1`: close at candle high.
-   `0`: close at candle midpoint.
-   `-1`: close at candle low.

Recent pressure:

\[ Pressure=`\frac{1}{5}`{=tex}`\sum`{=tex}*{i=0}\^{4}CLV*{t-i} \]

If `H = L`, mark the value unavailable or apply a documented neutral
convention. Do not divide by zero.

## 3.5 Volume Behaviour

Relative volume:

\[ RV=`\frac{V_t}{AverageVolume_{previous10}}`{=tex} \]

Use only the ten preceding completed candles in the denominator,
excluding the current candle. Consider time-of-day effects because
volume varies substantially during a trading session.

Volume-weighted directional participation:

\[ VP=`\frac{\sum_{i=0}^{9}V_i\times CLV_i}`{=tex}
{`\sum`{=tex}\_{i=0}\^{9}V_i} \]

Positive `VP` indicates that more volume occurred in candles closing
toward their highs. It is a proxy for participation, not direct proof of
buyer-initiated order flow.

If total volume is zero, mark the feature unavailable.

## 3.6 Volatility

Candle range:

\[ Range_t=H_t-L_t \]

Average range over ten candles:

\[ Volatility=`\frac{1}{10}`{=tex}`\sum`{=tex}*{i=0}\^{9}Range*{t-i} \]

Relative volatility:

\[ RelativeVolatility=`\frac{Volatility}{C_t}`{=tex}`\times100`{=tex} \]

## 3.7 Movement Efficiency

\[ Efficiency= `\frac{|C_t-C_{t-10}|}`{=tex}
{`\sum`{=tex}*{i=0}\^{9}\|C*{t-i}-C\_{t-i-1}\|} \]

Near 1 means movement is relatively directional; near 0 means price is
choppy or frequently reversing.

If the denominator is zero, mark the feature unavailable.

## 3.8 Pullback and Recovery

Recent peak:

\[ Peak=`\max`{=tex}(H\_{t-10},...,H_t) \]

Pullback:

\[ PB=`\frac{Peak-C_t}{Peak}`{=tex} \]

Pullback low is the lowest low during the defined pullback interval.

Recovery:

\[ Recovery=`\frac{C_t-PullbackLow}{PullbackLow}`{=tex} \]

The desired pattern is an established upward move, a controlled
retracement, reduced selling pressure, a recovery from the pullback low
and recovery supported by trading activity.

Define the pullback interval consistently and ensure the feature does
not use future candles.

------------------------------------------------------------------------

# 4. Statistical Prediction Engine

Use logistic regression as the initial baseline model. It is
interpretable, comparatively simple to train and useful for identifying
whether the proposed features contain predictive information.

## 4.1 Historical Training Samples

Generate one sample at each eligible historical decision timestamp.

Feature vector:

\[ X=\[R_3,R_5,R\_{10},A_3,S,Pressure,RV,VP,Efficiency,PB\] \]

Each sample must contain only features available at that timestamp.

Standardize continuous features using training-set statistics only:

\[ Z_i=`\frac{X_i-\mu_i}{\sigma_i}`{=tex} \]

Store the fitted means and standard deviations with the model so live
inference uses the same transformations.

Handle missing values with a documented training-time strategy. Do not
silently substitute arbitrary values.

## 4.2 Define the Target Correctly

Predict whether the required net-profit target is reached before the
protective stop within a fixed maximum holding horizon.

For each historical sample, define:

-   `EntryPrice`: realistic simulated entry fill.
-   `TargetPrice`: price required to achieve the configured net-profit
    target after costs.
-   `StopPrice`: protective stop.
-   `Horizon`: maximum holding time.

Label:

\[ Y=
```{=tex}
\begin{cases}
1 & \text{Target reached before stop within horizon}\\
0 & \text{Stop reached first or horizon expires}
\end{cases}
```
\]

If target and stop both appear inside the same OHLC candle and tick
ordering is unavailable, use conservative stop-first treatment. Prefer
tick-level replay when reliable tick data exists.

Include realistic entry and exit execution assumptions, brokerage,
taxes, exchange charges, slippage and partial fills where possible.

## 4.3 Logistic Regression

\[ P(Y=1)= `\frac{1}{1+e^{-(\beta_0+\sum_i\beta_iZ_i)}}`{=tex} \]

Train coefficients from historical observations. Use regularization and
select hyperparameters using chronological validation.

The output represents estimated target-first probability, not a
guaranteed chance of profit.

------------------------------------------------------------------------

# 5. Mathematical Price Prediction Engine

## 5.1 Fit a Short-Horizon Price Trajectory

Use logarithmic closing prices:

\[ p_t=`\ln`{=tex}(C_t) \]

Fit a quadratic least-squares model over the latest ten completed
candles:

\[ p\_{t+k}=a+bk+ck\^2 \]

Where `a` is fitted price level, `b` is directional component, `c` is
curvature/acceleration component and `k` is future candle index.

Predicted price:

\[ `\hat `{=tex}P\_{t+k}=e^{a+bk+ck^2} \]

Interpretation:

-   `b > 0`: upward fitted trajectory.
-   `c > 0`: increasing fitted trajectory.
-   `c < 0`: decelerating fitted trajectory.

This is a short-horizon baseline forecast, not a reliable standalone
predictor. Refit at each decision timestamp using only available
observations.

## 5.2 Forecast Uncertainty

Calculate residuals:

\[ e_i=p_i-`\hat `{=tex}p_i \]

Residual standard deviation:

\[ `\sigma`{=tex}\_e= `\sqrt{\frac{\sum e_i^2}{n-3}}`{=tex} \]

Use historical out-of-sample forecast errors at each forecast horizon to
estimate the distribution of future prices. Account for serial
dependence and changing volatility where appropriate.

Estimate:

\[ P(P\_{t+k}`\geq `{=tex}P\_{target}) \]

The trading decision should use the probability of hitting the target
before the stop, not merely the probability of being above the target at
a future timestamp.

## 5.3 Combine Mathematical and Statistical Models

Inputs to the combination model:

-   Statistical model probability.
-   Mathematical forecast and uncertainty features.
-   Relevant raw price features.

Train a calibrated meta-model:

\[ P\_{final}=f(P\_{stat},P\_{math},X) \]

Do not simply average probabilities. Their errors may be correlated.

Generate meta-model training inputs using chronological out-of-fold or
walk-forward predictions. Never train the meta-model on in-sample
predictions from base models.

------------------------------------------------------------------------

# 6. Profitability Engine

## 6.1 Minimum Net-Profit Target

Let:

-   `Q`: quantity.
-   `Pe`: estimated buy execution price.
-   `Cb`: total buy charges.
-   `Cs`: estimated sell charges.
-   `m`: required net return, `0.001` for 0.10%.

Required net profit:

\[ RequiredProfit=Q`\times `{=tex}P_e`\times0.001`{=tex} \]

Minimum sell value:

\[ SellValue\_{min}=QP_e+C_b+C_s+RequiredProfit \]

Minimum target price:

\[ P\_{target}= `\frac{QP_e+C_b+C_s+RequiredProfit}{Q}`{=tex} \]

When charges depend on final turnover or execution price, solve
iteratively using the actual broker charge schedule.

Include buy and sell brokerage, STT, exchange transaction charges, SEBI
charges, stamp duty, GST, bid/ask spread, expected slippage and market
impact.

Do not hardcode a generic charge amount. Charges must be configurable
and calculated using applicable broker and exchange rules.

## 6.2 Expected Net Return

\[ EV=P_w`\times `{=tex}AvgWin-P_l`\times `{=tex}AvgLoss \]

All returns must be net of trading costs.

Initial requirement:

\[ EV`\geq0.10`{=tex}% \]

Estimate expected value from the empirical or modelled outcome
distribution, not merely the nominal target and stop. Include
horizon-expiry outcomes and partial execution outcomes.

## 6.3 Reward/Risk

\[ RewardRisk=`\frac{ExpectedNetReward}{ExpectedNetRisk}`{=tex} \]

Initial requirement:

\[ RewardRisk`\geq1.5`{=tex} \]

Do not calculate reward/risk from gross price distances while ignoring
charges and slippage.

## 6.4 Quantity and Liquidity

Calculate maximum affordable quantity using available funds and
estimated costs:

\[ Q\_{max}= `\left`{=tex}`\lfloor`{=tex}
`\frac{AvailableFunds}{EstimatedCapitalPerShare}`{=tex}
`\right`{=tex}`\rfloor`{=tex} \]

Estimate executable quantity from available order-book depth and
expected market impact. Displayed depth may disappear before order
submission, so revalidate immediately before execution.

Reject or reduce the order if expected execution price makes the
net-profit requirement fail.

------------------------------------------------------------------------

# 7. Candidate Eligibility and Ranking

Initial research thresholds:

  Feature                         Initial requirement
  ----------------------------- ---------------------
  Five-candle return                         Positive
  Ten-candle return                          Positive
  Average recent acceleration                Positive
  Structure score                         At least 60
  Volume participation                       Positive
  Target-first probability               At least 65%
  Expected net return                  At least 0.10%
  Net reward/risk                        At least 1.5

These values must be tested and validated. Do not optimize them
repeatedly on the final test dataset.

Rank eligible stocks using normalized inputs:

\[ RankScore= 0.40P\_{final} +0.30EV\_{normalized} +0.20StructureScore
+0.10LiquidityScore \]

All inputs must be normalized to comparable 0--100 scales. Define and
persist the normalization method. Rank only stocks that pass every
mandatory eligibility condition.

Subscribe to the highest-ranked candidates subject to market-data
capacity, capital limits and portfolio risk limits.

------------------------------------------------------------------------

# 8. Entry Execution Algorithm

For each eligible stock:

1.  Confirm the latest completed candle and data freshness.
2.  Recalculate mathematical features.
3.  Recalculate the mathematical price forecast.
4.  Recalculate calibrated target-first probability.
5.  Recalculate target price, charges, slippage and expected net return
    using current executable prices.
6.  Estimate available quantity and market impact.
7.  Check portfolio exposure, open-position limits and trading-hour
    rules.
8.  Revalidate price immediately before order submission.
9.  Place the order only if all conditions still pass.
10. Record the feature snapshot, model version, prediction, expected
    costs and order result.

Do not enter if price has moved beyond the maximum permissible entry
deviation or if the trade no longer satisfies the net-profit
requirement.

------------------------------------------------------------------------

# 9. Exit Algorithm

Monitor each open position using live market data.

### A. Net Profit Target

Exit when realized net profit reaches the configured target after
applicable charges.

### B. Structural Failure

Exit when price breaks the latest confirmed protective swing low or
another validated protective price level.

### C. Probability Deterioration

Recalculate the probability of reaching the target. Exit if it falls
below a separately validated exit threshold and expected continuation is
no longer favourable.

Avoid excessive exits from noisy minute-to-minute probability changes.
Use a validated persistence rule or hysteresis if required.

### D. Time Expiration

Exit when the maximum holding horizon expires without reaching the
objective.

Maintain a hard protective stop. A stop order does not guarantee an
exact execution price during fast markets, gaps or illiquid conditions.

------------------------------------------------------------------------

# 10. Model Training and Validation

Training must happen offline, not in the live order-execution path.

Training pipeline:

1.  Collect historical one-minute OHLCV and, where available, tick and
    order-book data.
2.  Generate point-in-time feature snapshots.
3.  Simulate entries, exits, costs and execution outcomes.
4.  Create target-first labels.
5.  Train the mathematical forecast model.
6.  Train the statistical probability model.
7.  Generate chronological out-of-fold predictions.
8.  Train the probability combination model.
9.  Calibrate probabilities using separate validation data.
10. Evaluate on an untouched final test period.
11. Publish a versioned model only after validation.

Validation requirements:

-   Use chronological splits, never random splits across time.
-   Use walk-forward validation.
-   Apply a gap/embargo where overlapping outcome horizons could leak
    information across splits.
-   Include multiple market regimes and stocks.
-   Include realistic charges, spread, slippage, market impact, rejected
    orders and missed fills.
-   Avoid survivorship bias in the historical stock universe.
-   Compare against a simple momentum baseline.
-   Monitor calibration and model drift.
-   Keep a final untouched test period.

A predicted probability of 70% should correspond to approximately 70%
target-first outcomes over a sufficiently large set of comparable
out-of-sample predictions.

A minimum sample count alone does not establish statistical reliability.
Track confidence intervals and sample counts for probability buckets.

------------------------------------------------------------------------

# 11. Performance Metrics

  -----------------------------------------------------------------------
  Metric                              Purpose
  ----------------------------------- -----------------------------------
  Target-first rate                   Frequency of target reached before
                                      stop

  Probability calibration             Whether predicted probabilities are
                                      reliable

  Average realized net return         Net profitability per trade

  Maximum drawdown                    Worst peak-to-trough capital
                                      decline

  Profit factor                       Gross winning amount divided by
                                      gross losing amount

  Average holding time                Time spent in trades

  Slippage                            Difference between expected and
                                      actual execution

  Fill/rejection rate                 Execution reliability

  Trade frequency                     Number of trades generated

  Performance by market regime        Stability across conditions
  -----------------------------------------------------------------------

Primary performance metric:

\[ AverageRealizedNetReturn=
`\frac{\sum NetReturn_i}{NumberOfTrades}`{=tex} \]

A high win rate does not guarantee profitability. Evaluate average net
return, drawdown, tail losses and execution realism together.

------------------------------------------------------------------------

# 12. Suggested .NET Component Structure

  -----------------------------------------------------------------------
  Class                               Responsibility
  ----------------------------------- -----------------------------------
  `MarketDataProcessor`               Build and maintain one-minute
                                      candles

  `PriceFeatureCalculator`            Calculate mathematical features

  `PriceStructureAnalyzer`            Find confirmed swing highs/lows and
                                      structure

  `MathematicalPredictionEngine`      Estimate price trajectory and
                                      uncertainty

  `StatisticalPredictionEngine`       Estimate target-first probability

  `ProbabilityCalibrationService`     Calibrate probability outputs

  `TradeProfitCalculator`             Calculate charges, target and
                                      expected net return

  `LiquidityAnalyzer`                 Estimate executable quantity and
                                      slippage

  `StockRankingService`               Rank eligible stocks

  `TradeDecisionEngine`               Return BUY, WAIT or REJECT

  `TradeExitManager`                  Manage stops, targets and exits

  `ModelTrainingService`              Train and validate models offline

  `ModelRegistry`                     Store and load versioned validated
                                      models
  -----------------------------------------------------------------------

The live trading service must only perform inference using a validated
model version. It must not train or silently modify model parameters
during order execution.

------------------------------------------------------------------------

# 13. Initial Configuration

``` json
{
  "PredictionEngine": {
    "Enabled": true,
    "Mode": "Hybrid",
    "EntryTimeframe": "1m",
    "ContextTimeframe": "5m",
    "ObservationCandles": 20,
    "DirectionPeriods": [3, 5, 10, 20],
    "MinimumTargetFirstProbability": 0.65,
    "MinimumExpectedNetReturn": 0.001,
    "MinimumRewardRiskRatio": 1.5,
    "MinimumStructureScore": 60,
    "MinimumTrainingSamples": 10000,
    "MaximumPredictionHorizonMinutes": 10,
    "UseVolumeAnalysis": true,
    "UsePriceAcceleration": true,
    "UsePriceStructure": true,
    "UseMathematicalForecast": true,
    "UseStatisticalPrediction": true,
    "UseProbabilityCalibration": true,
    "IncludeTradingCharges": true,
    "IncludeSlippage": true,
    "PaperTrading": true,
    "VirtualTrading": false
  }
}
```

These settings are initial experimental defaults. Model availability,
data quality and validation status must be checked before enabling live
trading.

------------------------------------------------------------------------

# 14. Implementation Roadmap

## Phase 1 -- Mathematical Engine

Implement price returns, acceleration, confirmed swing highs and lows,
structure score, candle pressure, relative volume, volume participation,
volatility, movement efficiency, pullback and recovery.

Persist feature snapshots for every stock and decision timestamp.

Do not introduce machine learning until feature calculations are
verified.

## Phase 2 -- Historical Prediction Engine

Generate historical feature samples, simulate realistic target/stop
outcomes, implement quadratic price regression, train logistic
regression, combine model outputs using chronological out-of-fold
predictions, calibrate probabilities and validate on unseen periods.

## Phase 3 -- Paper Trading

Connect the engine to live market data, rank stocks, generate
BUY/WAIT/REJECT decisions, simulate realistic execution, record
predicted and realized outcomes, and compare actual results with
probability predictions.

## Phase 4 -- Controlled Live Deployment

Only after independent out-of-sample and paper-trading validation:

-   Enable live execution behind a feature flag.
-   Use strict capital and position limits.
-   Monitor slippage and probability calibration.
-   Automatically disable new entries if data quality or model health
    fails.
-   Retain an auditable record of every decision.

------------------------------------------------------------------------

# 15. Core Decision Pseudocode

``` csharp
foreach (var stock in subscribedStocks)
{
    var candles = candleStore.GetLastCandles(stock, 20);
    var market = marketData.GetLatest(stock);

    if (!market.IsValid || candles.Count < 20)
        continue;

    var features = priceFeatureCalculator.Calculate(candles);

    if (features.Return5 <= 0 ||
        features.Return10 <= 0)
        continue;

    if (features.StructureScore < 60 ||
        features.VolumeParticipation <= 0)
        continue;

    var forecast =
        mathematicalPredictionEngine.Predict(features);

    var probability =
        statisticalPredictionEngine.Predict(
            features,
            forecast);

    var execution =
        profitCalculator.Calculate(
            market,
            availableBalance);

    if (!execution.IsProfitable)
        continue;

    if (probability.TargetFirst < 0.65 ||
        probability.ExpectedNetReturn < 0.001 ||
        execution.RewardRiskRatio < 1.5)
        continue;

    if (!executionEngine.IsPriceStillValid(
            stock,
            execution))
        continue;

    await tradeExecutionService.BuyAsync(
        stock,
        execution.Quantity,
        execution.StopPrice,
        execution.TargetPrice);
}
```

This is flow-level pseudocode. Production code must also handle
duplicate signals, concurrent orders, partial fills, order timeouts,
stale data, position reconciliation, rejected orders and race
conditions.

------------------------------------------------------------------------

# 16. Non-Negotiable Design Rules

1.  Do not use traditional technical indicators.
2.  Do not use future information in feature calculations.
3.  Do not backdate swing-point confirmation.
4.  Do not assume a target is reached merely because a future candle's
    high exceeds it when stop ordering is ambiguous.
5.  Do not ignore brokerage, taxes, spread, slippage or market impact.
6.  Do not treat model probability as a guarantee.
7.  Do not train models in the live order-execution path.
8.  Do not tune parameters on the final test dataset.
9.  Do not place an order if the live executable price invalidates the
    expected net return.
10. Keep paper trading enabled during initial deployment and validation.
11. Keep prediction, paper trading and live execution controls
    independently configurable.
12. Log the complete feature snapshot, model version, probability,
    forecast, target, stop, estimated charges and final decision for
    every candidate.

------------------------------------------------------------------------

# Final Objective

The engine should identify stocks where mathematical price behaviour
supports an upward move, historical observations support the predicted
continuation, calibrated probability of reaching the net-profit target
before the protective stop meets the configured threshold, expected net
return is at least 0.10%, and liquidity and execution costs permit a
realistic trade.

**The objective is not to predict every upward candle. It is to identify
statistically defensible, executable opportunities where the expected
net reward justifies the risk.**
