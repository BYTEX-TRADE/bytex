# Variance-ratio regime breakout (C# strategy)

A long-only BTCUSDT breakout whose risk is set by a rolling **Lo-MacKinlay variance ratio**, a
statistical test of whether returns are persisting (trend), snapping back (mean reversion) or
neither (random walk). The run covers four years of real Binance 4-hour candles, comes with a
control run that ignores the ratio, and reports the result as it is, including the parts that
did not work.

## The idea

If price is a random walk, the variance of a *q*-bar return is *q* times the variance of a
one-bar return. The variance ratio compares the two:

```
VR(q) = Var(q-bar return) / (q · Var(1-bar return))
```

- **VR > 1:** returns are positively autocorrelated. Moves keep going, which is where a breakout
  should work.
- **VR < 1:** returns are negatively autocorrelated. Moves snap back, so a breakout is likely to fail.
- **VR ≈ 1:** a random walk. A breakout is a coin flip minus costs.

Most trend filters (ADX, moving-average slope, efficiency ratio) measure how far price has moved.
The variance ratio measures whether returns are *serially dependent*, which is what a breakout is
actually betting on. It also comes with a test statistic, so "trending" means significantly
different from a random walk rather than a threshold someone picked.

`VarianceRatio.cs` is the estimator from Lo & MacKinlay (1988, *Review of Financial Studies* 1(1)).
It uses overlapping *q*-bar sums and the bias corrections from the paper, over a rolling window of
*n* returns:

```
mu   = Σ r / n
varA = Σ (r − mu)² / (n − 1)
varC = Σ over every overlapping q-bar window (Σ r − q·mu)² / m,   m = q (n − q + 1)(1 − q/n)
VR   = varC / varA
z    = (VR − 1) / sqrt( 2 (2q − 1)(q − 1) / (3 q n) )        (homoskedastic statistic)
```

Returns are simple returns in `decimal`, so the regime on a given bar is the same on every
operating system. The only floating-point call is one `Math.Sqrt` of a configuration constant,
and IEEE 754 rounds that correctly everywhere.

## Market, data and timeframe

- **Instrument:** `bx-market:v2/BINANCE/BTCUSDT`, spot, cash account with no leverage, 0.1%
  maker and taker fee. Tick 0.01 USDT, step 0.00001 BTC.
- **Candles:** 4-hour, `bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`.
- **Period:** 2022-01-01 04:00 to 2026-01-01 00:00 UTC (bar close times), 8,766 bars, covering
  the 2022 bear market, the 2023–24 recovery and 2025.
- **Source:** Binance's public monthly kline archive (`data.binance.vision`). Every zip is checked
  against Binance's own `.CHECKSUM` file. The merged CSV that gets imported has SHA-256
  `8f0c8d0aaa3c8880dcf60f1abbc26d9f6e0132f49ddf7c9de0182d021f3ba6fc`.
- **Timestamps:** Binance stamps a kline with its open time, and the engine stamps a bar with its
  close. The script therefore imports open time + 4 h, so no bar is visible before it has
  finished. Binance switched from milliseconds to microseconds in 2025, and the script handles both.

## Rules

| | |
| --- | --- |
| Variance ratio | n = 180 four-hour returns (30 days), q = 6 bars (1 day) |
| Regime | **trend** if z ≥ 1.0, **mean-reverting** if z ≤ −1.0, otherwise **neutral** |
| Breakout | close ≥ highest high of the previous 6 bars, close > EMA(100), and the last 6 returns sum to > 0 |
| Entry | market buy on the bar close when flat and the breakout holds |
| Risk per trade | 1% of closed-trade equity at the initial stop (3 × ATR(14) below the close) |
| Regime scaling | trend: full risk · neutral: half risk · mean-reverting: no trade |
| Size cap | at most 90% of closed-trade equity in notional (spot, no leverage) |
| Exit | chandelier: close below the highest high since entry − 3 × ATR(14) |
| Regime exit | close the trade as soon as z ≤ −1.0 (the market has started snapping back) |
| Drawdown brake | risk halves once closed-trade equity is 10% below its peak. At 20% the strategy stops opening trades |

The "closed-trade equity" is the USDT balance while flat. The strategy only sizes a trade when it
holds nothing, so on a cash account that balance is the whole account.

The control run (`backtest-control.json`) is the identical strategy with
`neutralRiskScale = meanRevertingRiskScale = 1`. It takes every breakout at full risk, never uses
the regime exit, and therefore shows what the variance ratio adds.

## Reproduce

From the repository root (engine commit `9a6856b1`, .NET 10 SDK):

```sh
# 1. data: downloads 48 monthly archives, verifies checksums, builds ./catalog-vr
bash examples/community/eltanque81-variance-ratio-regime/prepare-data.sh

# 2. build the plugin
dotnet build examples/community/eltanque81-variance-ratio-regime/Bytex.Community.VarianceRatioRegime.csproj -c Release -o ./plugins-vr

# 3. run the strategy and the control
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins-vr backtest \
  --config examples/community/eltanque81-variance-ratio-regime/backtest.json --output ./reports-vr
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins-vr backtest \
  --config examples/community/eltanque81-variance-ratio-regime/backtest-control.json --output ./reports-vr

# 4. unit tests of the estimator
dotnet test examples/community/eltanque81-variance-ratio-regime/tests
```

Two runs give identical `result.json` files apart from `runStarted`, `runFinished` and
`elapsedSeconds`.

## Results (USDT, starting balance 100,000.00)

From `result.json`:

| Figure | Strategy | Control (every breakout, full risk) |
| --- | --- | --- |
| Orders / fills | 268 / 268 | 286 / 286 |
| Positions (all closed) | 134 | 143 |
| Win rate | 27.6% (37 W / 97 L) | 32.2% (46 W / 97 L) |
| Average winner / loser | +1,404.22 / −417.13 | — |
| Ending balance | **111,494.72** | 120,755.66 |
| Return | **+11.49%** | +20.76% |
| Commissions | 4,466.43 | 9,163.83 |
| Max drawdown | **7,941.60 (6.65%)** | 17,070.27 (12.39%) |
| Sharpe / Sortino | 0.42 / 0.72 | 0.42 / 0.70 |
| Profit factor | **1.28** | 1.24 |
| Exits | 113 chandelier, 21 regime flip | 142 chandelier |

By year, from `positions.csv`, as realized PnL by close date:

| Year | Trades | PnL (USDT) | Win rate |
| --- | --- | --- | --- |
| 2022 | 26 | −3,398.11 | 23% |
| 2023 | 37 | +9,935.25 | 30% |
| 2024 | 36 | +10,473.38 | 42% |
| 2025 | 35 | −5,515.80 | 14% |

## What the evidence says

**The control makes more money, but at full risk, so that comparison is unfair.** The strategy
spends roughly half its risk budget because most breakouts happen in neutral regimes. A fairer
control is the plain breakout at **0.5% risk**. It ends at +10.28% with a 6.79% drawdown, Sharpe
0.41 and profit factor 1.25. Against that baseline the variance ratio adds a little (+11.49%,
6.65%, 0.42, 1.28), and **a little is all it adds on this data.**

That is the honest result. On BTCUSDT 4h from 2022 to 2025, a variance-ratio gate improves the
trade mix slightly and cuts drawdown, but most of the improvement over the full-risk breakout
comes from taking less risk.

Engine runs of the same strategy across the neighbouring parameters:

| n | q | z | Positions | Return | Max DD | Sharpe | Profit factor |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 120 | 4 | 1.0 | 138 | −0.47% | 9.03% | −0.00 | 0.99 |
| 120 | 4 | 1.5 | 149 | +0.66% | 8.79% | 0.05 | 1.02 |
| 120 | 6 | 1.0 | 132 | +13.93% | 6.71% | 0.54 | 1.36 |
| 120 | 6 | 1.5 | 142 | +6.04% | 8.47% | 0.27 | 1.16 |
| 120 | 8 | 1.0 | 129 | +14.87% | 6.40% | 0.58 | 1.42 |
| 120 | 8 | 1.5 | 138 | +7.21% | 8.23% | 0.30 | 1.19 |
| 180 | 4 | 1.0 | 137 | −4.76% | 8.69% | −0.21 | 0.88 |
| 180 | 4 | 1.5 | 146 | +5.38% | 8.87% | 0.22 | 1.12 |
| **180** | **6** | **1.0** | **134** | **+11.49%** | **6.65%** | **0.42** | **1.28** |
| 180 | 6 | 1.5 | 146 | +13.62% | 7.94% | 0.49 | 1.31 |
| 180 | 8 | 1.0 | 127 | +9.54% | 9.52% | 0.36 | 1.24 |
| 180 | 8 | 1.5 | 142 | +8.88% | 6.60% | 0.36 | 1.22 |
| 240 | 4 | 1.0 | 125 | +8.81% | 8.02% | 0.34 | 1.22 |
| 240 | 4 | 1.5 | 133 | +10.80% | 7.22% | 0.41 | 1.27 |
| 240 | 6 | 1.0 | 127 | +18.82% | 6.43% | 0.61 | 1.47 |
| 240 | 6 | 1.5 | 136 | +13.43% | 6.43% | 0.50 | 1.34 |
| 240 | 8 | 1.0 | 123 | +23.71% | 6.55% | 0.66 | 1.59 |
| 240 | 8 | 1.5 | 134 | +12.38% | 6.49% | 0.47 | 1.32 |

Sixteen of the eighteen are profitable. A horizon of q = 4 bars (16 hours) is clearly too short
to measure persistence on 4h candles. With q ≥ 6, 8 of 12 cells beat the half-risk control's
Sharpe of 0.41. The longer windows look better, but the submitted parameters were **not** taken
from the best cell. They are the middle of the grid and were fixed before this table was run.
They were not chosen blind, though. A Python prototype of the hard-gated breakout, using the
engine's fill rule, had already been run over the same 27 combinations of n, q and z on the same
data. There, n = 180, q = 6 looked reasonable and the gate beat the ungated breakout in 16 of 27
cells, which is close to chance. The best cell in this table is a result of having looked.

### How the parameters were arrived at

These are the things a reviewer should discount for:

1. The first version traded **1-hour** candles and also ran a mean-reversion playbook (buying the
   lower Bollinger band when VR < 1). It lost 20% and hit the drawdown halt. In a prototype, both the 1h
   breakout and the dip-buying lost money even before costs. The
   engine's market fill is deliberately conservative: half way from the close toward the
   bar's high for a buy, or toward its low for a sell. On a big red bar that is
   expensive, and it removes the small gross edge dip-buying had on 4h as well.
2. The move to 4h candles and a breakout-only playbook happened after seeing that. The
   variance-ratio constants (30 days, one day) are round calendar lengths rather than fitted values.
3. A hard gate (trade only when z ≥ 1, `neutralRiskScale = 0`) was also run. It made 27 trades,
   returned +4.63%, had a 5.98% drawdown and profit factor 1.33, and a Sharpe of 0.24: better
   trades, but too few of them. Scaling risk by regime was decided as the final variant
   **before** it was run, and nothing was tried after it except the control at half risk and the
   grid above.

## Tests

`tests/` holds xUnit tests of the estimator:

- two cases worked by hand: returns +10, +10, −10, −10% give VR = 2, z = 2, and alternating
  returns give VR = 0, z = −2;
- the rolling window against a from-scratch reference written straight from the paper's
  definitions in the test project, after 400 updates;
- positively and negatively autocorrelated AR(1) paths move the ratio significantly up and down,
  and an uncorrelated path stays inside |z| < 3;
- warm-up, a flat market, `Reset`, and argument checks.

## Files

| File | What it is |
| --- | --- |
| `VarianceRatio.cs` | the rolling Lo-MacKinlay estimator and its z statistic |
| `VarianceRatioRegime.cs` | the strategy and its typed configuration |
| `VarianceRatioRegimePlugin.cs` | the `IPlugin` that makes it loadable with `--plugins` |
| `Bytex.Community.VarianceRatioRegime.csproj` | builds the plugin assembly |
| `prepare-data.sh` | downloads, verifies and imports the Binance data, and writes the instrument definition |
| `backtest.json` | the strategy run |
| `backtest-control.json` | the same breakout without the variance ratio |
| `result.json` | the engine's result for `backtest.json` |
| `tests/` | unit tests for `VarianceRatio` |

This is research code, not investment advice. Four years of one market is a small sample, and
the result above is about the size of the noise.
