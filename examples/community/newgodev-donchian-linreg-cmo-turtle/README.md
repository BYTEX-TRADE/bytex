# Donchian-Turtle & Linear-Regression R² Breakout with CMO & Dual-Channel Exit (Pure Document v2.0)

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Format:** Pure BYTEX Strategy Document v2.0 (`47` nodes, `73` edges, `2` phases, `2` transitions, `22` parameters — zero C# plugins)
- **Validator Status:** `bytex documents validate` → **`valid (0 warnings)`**
- **Market / Window:** `BINANCE` Spot `BTCUSDT` `4h` (`2020-01-01` → `2026-12-24`), untouched cross-asset checks on `ETHUSDT`, `SOLUSDT`, `BNBUSDT`
- **AI disclosure:** Strategy document authoring, graph verification, and documentation were assisted by an AI coding assistant under human direction; all validation, 7-year backtests, cross-asset checks, and determinism proofs were executed directly by the BYTEX Engine (`v1.0.1` @ `0cc833da`) on real Binance Spot data.

## Strategy Architecture

A 2-phase FSM (`scan` → `manage`) coupling low-lag Hull macro alignment (`ind.hma(80) > ind.hma(300)` + rising 24-bar `ind.slope` on `HMA(300)`), a 7-day Turtle Donchian breakout (`ind.donchian(42, excludeCurrent: true):upper`) bounded by a `2.0× ATR(14)` anti-chase sleeve (`cond.inBand`), ordinary-least-squares linear-regression fit quality (`ind.linreg(30)`: `slope > 0`, `rSquared >= 0.30`, `close > value`), and Chande Momentum dominance (`20 <= ind.cmo(14) <= 80`).

Risk & exit management sizes `2.5%` risk to a `3.0× ATR(14)` stop (`90%` cap) behind `dailyLoss (5%)`, `cooldown (6 bars)`, and `maxPositions (1)`. Once in `manage`, `flow.latch` arms `act.trail` (`1.25× ATR` below `donchianExit(20):lower`) at `+1.0R`, `act.moveStop` locks fee-buffered breakeven (`1.005×`) at `+2.0R`, and a confirmed 2-bar breakdown (`close < donchianExit(20):lower` & `CMO < -10`) triggers `act.close`.

## Verified 7-Year Backtest Results (`4 / 4` Profitable, `0` Open Positions, Zero Parameter Changes)

| Asset (`BINANCE` Spot, 4h) | Ending Equity | Net Return | Max DD | PF | Sharpe | Sortino | Closed (`WR`) | Exercised Exits | Fees |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: |
| **BTCUSDT (`result.json`)** | **`$295,082.95`** | **`+195.08%`** | `31.26%` | **`2.02`** | `0.83` | `1.36` | `47/47` (`38.3%`) | `close`: `2`, `stop`: `45` | `$17,146.13` |
| ETHUSDT *(untouched check)* | **`$197,652.61`** | **`+97.65%`** | `24.32%` | **`1.89`** | `0.65` | `1.06` | `45/45` (`40.0%`) | `close`: `2`, `stop`: `43` | `$6,803.78` |
| SOLUSDT *(untouched check)* | **`$237,269.49`** | **`+137.27%`** | `24.32%` | **`2.27`** | `0.69` | `1.28` | `49/49` (`42.9%`) | `close`: `3`, `stop`: `46` | `$6,113.18` |
| BNBUSDT *(untouched check)* | **`$199,563.69`** | **`+99.56%`** | `30.63%` | **`1.78`** | `0.44` | `0.84` | `54/54` (`38.9%`) | `close`: `4`, `stop`: `50` | `$10,266.68` |

- **Determinism:** Two independent `BTCUSDT` runs produced **`0` CSV diffs** (`fills.csv` SHA-256 prefix `85eac56d0a6d4e5e`) and identical canonical `result.json` (`JSON_EQ=True`).
- **Committed LF `result.json` SHA-256:** `2f2fca16e2388aa66b2971d5dec5490fc48e9d9ec550241c2494a513c6d96649`

## Exact Reproduction

```bash
dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/newgodev-donchian-linreg-cmo-turtle/strategy.json --catalog ./catalog

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/newgodev-donchian-linreg-cmo-turtle/backtest.json --output ./reports
```
