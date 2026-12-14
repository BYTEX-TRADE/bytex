# VWAP + Bollinger Lower-Band Reclaim Mean Reversion (`xieyangbaba-lab-vwap-bbands-reversion`)

An original **Strategy Document v2** entry for BYTEX combining a Bollinger lower-band reclaim trigger, daily VWAP discount filter, ADX trend-strength ceiling, RSI ceiling, and post-loss cooldown with ATR-based protective stops and a VWAP profit target.

## Trading Idea & Market

- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (Spot `BTC/USDT`)
- **Timeframe:** `1-minute` bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Regime & Edge:** Instead of taking trend-following EMA crossovers, this strategy looks for short-term exhaustion dips inside non-runaway regimes (`ADX(14) < 32`) where price reclaims the 20-bar lower Bollinger Band (`2.0` standard deviations) while still discounted below daily VWAP.

### Entry Conditions (Long-Only, Only When Flat)

All five conditions must hold at bar close:
1. `bars:close` crosses **above** `bb:lower` (`ind.bbands`, `period = 20`, `k = 2`)
2. `bars:close` is strictly **below** daily `vwap:value` (`ind.vwap`)
3. `adx:value < 32` (`ind.adx`, `period = 14`) — avoids catching falling knives during strong directional trends
4. `rsi:value < 55` (`ind.rsi`, `period = 14`) — avoids late-stage momentum entries
5. `risk.cooldown` (`bars = 6`, `afterAnyClose = false`) is `ok` — pauses new entries for 6 bars after a losing trade

### Position Sizing & Risk Rules

- **Sizing:** `riskPercent = 0.25%` of free quote balance against the structural stop level (`20-bar range low`), capped at `maxPercentOfBalance = 2.5%` to keep fills aligned with simulated book depth.
- **Stop Loss (`risk.exit`):** `level.range(20)` low minus `1.5 × ATR(14)`.
- **Take Profit (`risk.exit`):** Dynamic `level` target wired to daily `vwap:value`.
- **Trailing & Time Stop:** Moves stop to breakeven (`+0%`) after `+1R`, with a `90-bar` time stop.

---

## Reproducing the Backtest

Verified on **BYTEX `main`** (2026-12-14, `.NET SDK 10.0.405`, Windows 11).

### 1. Generate the deterministic sample catalog

Uses `Bytex.Examples`'s deterministic seeded random-walk generator (`seed = 7`, `startPrice = 50000`, `5000` 1-minute bars from `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, `0.1%` maker/taker fee, `SIM` `ohlcPath` fill simulation, starting balances `1,000,000 USDT` and `10 BTC`):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

### 2. Validate the strategy document against the catalog

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/xieyangbaba-lab-vwap-bbands-reversion/strategy.json --catalog ./catalog
```

Expected output: `VWAP Bollinger ADX Mean Reversion: valid (0 warnings)`.

### 3. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/xieyangbaba-lab-vwap-bbands-reversion/backtest.json --output ./reports
```

The engine writes `./reports/xieyangbaba-lab-vwap-bbands-reversion/result.json` (identical across repeated runs).

---

## Verifiable Results (`result.json`)

From running `backtest.json` over the 5,000-bar synthetic catalog:

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Iterations | `5000` | 1-minute bars (`0.54s` elapsed) |
| Total Orders | `86` | `faultedStrategies: []` |
| Closed Positions | `28` | `4` winners / `24` losers (`14.29%` win rate, `0` open) |
| Starting Balance | `1,000,000.00` | `USDT` (plus `10.00 BTC`) |
| Ending Balance | `998,767.30926298` | `USDT` (`BTC` unchanged at `10.000000`) |
| Realized PnL | `-1,232.69073702` | `USDT` (`-0.1233%` return) |
| Total Commissions | `1,399.40127525` | `USDT` |
| Max Drawdown | `1,290.18241221` | `USDT` (`0.1290%`) |

*(Note: On the synthetic un-mean-reverting `seed = 7` random walk, taker fees exceed gross mean-reversion edge, which is accurately reflected in `result.json` without overfitting or curve-fitting.)*
