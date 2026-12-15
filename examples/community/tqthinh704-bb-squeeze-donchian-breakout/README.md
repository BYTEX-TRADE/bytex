# Bollinger Squeeze Donchian Breakout with Supertrend Filter

An original Version 2 Bytex Strategy Document (`strategy.json`) combining volatility contraction filtering, channel breakout execution, trend alignment, and multi-layered portfolio risk controls.

## Trading Idea

Breakouts that occur after low-volatility compression tend to have cleaner follow-through than breakouts after extended swings:

1. **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT` on 1-minute provider candles (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
2. **Volatility Squeeze Filter:** `ind.bbands` (`period = 20`, `k = 2`) relative band width `(Upper - Lower) / Middle` must be `< 0.025` (`inSqueeze`).
3. **Trend Alignment:** `ind.supertrend` (`period = 10`, `multiplier = 2.5`) direction must be bullish (`>= 1`, `trendBull`).
4. **Channel Breakout Trigger:** Candle close crosses above `ind.donchian` (`period = 20`, `excludeCurrent = true`) upper band at bar close (`cond.cross`, `breakout`).
5. **Portfolio Risk Guards:** `risk.cooldown` (`15` bars after losing closes) and `risk.dailyLoss` (`3%` UTC daily loss cap).
6. **Position Sizing & Exits:**
   - `act.order` enters long at market when flat with `riskPercent` sizing (`1%` equity risk per trade against `dc:lower`, hard-capped at `25%` free quote balance via `maxPercentOfBalance`).
   - `risk.exit` places an ATR-buffered protective stop (`dc:lower - 1.0 * ATR(14)`), `2.5R` take-profit target, `+1.0R` breakeven trail, and a `240`-bar time stop.
   - Phases (`entry` ↔ `manage`) isolate signal evaluation from always-active indicators and risk nodes.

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/tqthinh704-bb-squeeze-donchian-breakout/strategy.json --catalog ./catalog

# 2. Execute deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/tqthinh704-bb-squeeze-donchian-breakout/backtest.json --output ./reports
```

The engine writes `reports/tqthinh704-bb-squeeze-donchian-breakout/result.json`.

## Verified Figures (`result.json`)

Verified identical across two independent runs on `.NET 10.0.405` (Windows 11 x64):

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations | 20,000 | 1m bars |
| Total orders | 314 | orders |
| Fills | 240 | fills |
| Positions (closed / open) | 91 (90 / 1) | positions |
| Win rate (winners / losers) | 58.9% (53 / 37) | % (count) |
| Starting balance | 100,000.00 | USDT (`0 BTC`) |
| Ending cash / open inventory | 80,498.02 USDT + 0.283556 BTC | USDT + BTC (`80498.01935235 USDT`) |
| Realized PnL | +7,339.64 (+7.34%) | USDT (`7339.63730823`) |
| Total commissions | 4,690.40 | USDT (`4690.39885978`) |
| Max drawdown | 1,118.50 (1.07%) | USDT (`1118.50110511`, `1.071569%`) |
| Sharpe / Sortino / Profit factor | 11.89 / 31.29 / 2.38 | ratio |
| Expectancy | +81.85 | USDT / closed trade |
