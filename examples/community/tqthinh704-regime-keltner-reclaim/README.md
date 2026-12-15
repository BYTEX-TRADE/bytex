# Regime-Filtered Keltner Reclaim with MFI & Risk Guards

An original Version 2 Bytex Strategy Document (`strategy.json`) that enters long pullbacks inside confirmed directional uptrends while enforcing multi-layer risk controls.

## Trading Idea

Many trend-following entries chase breakouts after volatility expands. This strategy waits for trend confirmation first, then enters on controlled mean-reversion pullbacks back above the lower Keltner band:

1. **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT` on 1-minute provider candles (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
2. **Trend Regime Filter:** `ind.adx` (`period = 14`) must be `>= 15` (`adxStrong`) and `+DI > -DI` (`bullDi`).
3. **Pullback Reclaim Entry:** Candle close crosses above `ind.keltner` (`period = 20`, `k = 0.75`, `atrPeriod = 14`) lower band (`reclaim`, confirmed at bar close) while `ind.mfi` (`period = 14`) remains `< 75` (`mfiOk`) to avoid late volume exhaustion.
4. **Portfolio Risk Guards:** `risk.cooldown` blocks new entries for `20` bars after any losing trade (`afterAnyClose = false`), and `risk.dailyLoss` halts new entries if UTC realized daily loss reaches `3%` of balance.
5. **Position Sizing & Exit Management:**
   - `act.order` enters long at market when flat using `riskPercent` sizing (`1%` equity risk per trade against the lower Keltner stop reference, hard-capped at `20%` of free quote balance via `maxPercentOfBalance`).
   - `risk.exit` anchors the protective stop at `keltner:lower - 1.5 * ATR(14)`, sets a `2.5R` take-profit target, trails the stop to breakeven after `+1.0R`, and closes stale trades after a `180`-bar time stop.
   - Phases (`entry` → `manage` on `buy:filled`, returning to `entry` on `protect:closed`) isolate signal gates cleanly from always-active indicators and risk trackers.

## Input Data & Reproducibility

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Synthetic dataset:** Generated deterministically from `examples/Bytex.Examples` (`TestData.BtcUsdt()` and `TestData.RandomWalkBars`, `startPrice = 50000`, `seed = 7`, `20,000` 1-minute bars spanning `2025-01-01T00:01:00Z` to `2025-01-14T21:20:00Z`).
- **Simulation assumptions (`backtest.json`):** Venue `SIM` (`cash` account, `netting` OMS, `ohlcPath` bar execution), starting balance `100,000 USDT` (`0 BTC`), spot maker/taker fees `0.10%` (`0.001`).
- **Catalog artifact SHA-256 (`write-sample-catalog ./catalog 20000`):**
  - `instruments/bx-market%3Av2%2FSIM%2FBTCUSDT.json`: `1609235DB73FE2F6091842C8EE0A6834E39D9E16F8C3A51E27835F711CB1FE3A`
  - `bars/bx-candle%3Av2%2FSIM%2FBTCUSDT%2Fminute%2F1%2Flast%2Fprovider/segments/85383c49c0d34dda80f6069e86f0545d.parquet`: `360B9BAB76D6EE772094F9DE76EE802E5F94C6B0740561AF6C1CFC764D760B93`

## Reproduce the Run

Run from the repository root:

```sh
# 1. Validate strategy document against catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/tqthinh704-regime-keltner-reclaim/strategy.json --catalog ./catalog

# 2. Execute deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/tqthinh704-regime-keltner-reclaim/backtest.json --output ./reports
```

The engine writes `reports/tqthinh704-regime-keltner-reclaim/result.json`.

## Verified Figures (`result.json`)

Verified identical across two independent runs on `.NET 10.0.405` (Windows 11 x64):

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations | 20,000 | 1m bars |
| Total orders | 98 | orders |
| Fills | 75 | fills |
| Positions (closed / open) | 32 (32 / 0) | positions |
| Win rate (winners / losers) | 40.6% (13 / 19) | % (count) |
| Starting equity | 100,000.00 | USDT |
| Final equity (`endingBalance`) | 100,036.65 | USDT (`100036.65212887`) |
| Realized / total PnL | +36.65 (+0.04%) | USDT (`36.65212887`) |
| Total commissions | 1,281.21 | USDT (`1281.20817945`) |
| Max drawdown | 683.17 (0.68%) | USDT (`683.17143943`, `0.680969%`) |
| Sharpe / Sortino / Profit factor | 0.33 / 0.49 / 1.03 | ratio |
