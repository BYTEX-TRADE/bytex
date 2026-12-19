# MFI Pullback with Ichimoku Cloud and Linear Regression Trend Filter

An original Version 2 Bytex Strategy Document (`strategy.json`) combining volume-weighted pullback confirmation, Ichimoku cloud trend structure, linear-regression slope and fit-quality gating, and multi-layered portfolio risk controls.

## Trading Idea

Pullbacks showing selling exhaustion (low volume-weighted Money Flow Index) that reclaim a rising, well-fitted regression line above the current Ichimoku cloud target continuation within an established uptrend:

1. **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT` on 1-minute provider candles (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
2. **Pullback Exhaustion Filter:** `ind.mfi` (`period = 14`) must be `< 40` (`mfiLow`).
3. **Mean-Reclaim Trigger:** Bar close crosses above `ind.linreg` (`period = 30`) fitted value at bar close (`lrReclaim`, `cond.cross`, `barClose`).
4. **Trend & Fit-Quality Alignment (`trendOk`):**
   - Bar close sits strictly above `ind.ichimoku` (`9/26/52`) current-bar cloud top (`aboveCloud`).
   - `ind.linreg` slope is strictly positive (`> 0`, `slopeUp`).
   - `ind.linreg` `rSquared >= 0.15` (`goodFit`) to filter choppy sideways ranges.
5. **Portfolio Risk Guards:** `risk.cooldown` (`20` bars after losing closes) and `risk.dailyLoss` (`3%` UTC daily loss cap).
6. **Position Sizing & Exits:**
   - `act.order` enters long at market when flat with `riskPercent` sizing (`1%` equity risk against `ichi:cloudBottom`, capped at `25%` free quote balance).
   - `risk.exit` places an ATR-buffered protective stop (`ichi:cloudBottom - 1.25 * ATR(14)`), `2.5R` take-profit target, `+1.0R` breakeven trail, and a `240`-bar time stop.
   - Phases (`entry` ↔ `manage`) isolate signal evaluation from always-active indicators and risk nodes.

## Input Data & Reproducibility

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Synthetic dataset:** Generated deterministically from `examples/Bytex.Examples` (`write-sample-catalog ./catalog 20000`, `20,000` 1-minute bars spanning `2025-01-01T00:01:00Z` to `2025-01-14T21:20:00Z`).
- **Simulation assumptions (`backtest.json`):** Venue `SIM` (`cash` account, `netting` OMS, `ohlcPath` bar execution), starting balance `100,000 USDT` (`0 BTC`).
- **Catalog artifact SHA-256:**
  - `instruments/bx-market%3Av2%2FSIM%2FBTCUSDT.json`: `1609235DB73FE2F6091842C8EE0A6834E39D9E16F8C3A51E27835F711CB1FE3A`
  - `bars/bx-candle%3Av2%2FSIM%2FBTCUSDT%2Fminute%2F1%2Flast%2Fprovider/segments/*.parquet`: `360B9BAB76D6EE772094F9DE76EE802E5F94C6B0740561AF6C1CFC764D760B93`

## Reproduce the Run

Run from the repository root:

```sh
# 1. Generate deterministic sample catalog and validate strategy document
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/tqthinh704-mfi-linreg-ichimoku-pullback/strategy.json --catalog ./catalog

# 2. Execute deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/tqthinh704-mfi-linreg-ichimoku-pullback/backtest.json --output ./reports
```

The engine writes `reports/tqthinh704-mfi-linreg-ichimoku-pullback/result.json`.

## Verified Figures (`result.json`)

Verified on `.NET 10` (Windows 11 x64), `documents validate` reports `valid (0 warnings)`:

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations | 20,000 | 1m bars |
| Total orders | 73 | orders |
| Fills | 61 | fills |
| Positions (closed / open) | 22 (22 / 0) | positions |
| Win rate (winners / losers) | 40.91% (9 / 13) | % (count) |
| Starting balance | 100,000.00 | USDT (`0 BTC`) |
| Ending balance | 100,163.47 | USDT (`100163.4654896`, `0 BTC`) |
| Realized PnL | +163.47 (+0.16%) | USDT (`163.4654896`) |
| Total commissions | 1,098.81 | USDT (`1098.8113977`) |
| Max drawdown | 760.09 (0.76%) | USDT (`760.09437289`, `0.759263%`) |
| Sharpe / Sortino / Profit factor | 0.68 / 1.15 / 1.09 | ratio |
| Expectancy | +7.43 | USDT / closed trade |
| Average winner / loser | +217.12 / -137.74 | USDT |
