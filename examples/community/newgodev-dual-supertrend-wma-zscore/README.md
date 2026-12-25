# Dual-Horizon Supertrend & WMA Macro with Statistical Z-Score Expansion & Partial Scale-Out

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Strategy ID:** `newgodev-dual-supertrend-wma-zscore`
- **Strategy Type:** Pure BYTEX Strategy Document v2.0 (`strategy.json`, zero custom C# plugin — `51` nodes, `76` edges, `2` phases, `2` transitions, `24` parameters)
- **Primary Market:** Binance Spot `BTCUSDT` 4-hour OHLCV bars (`2020-01-01` → `2026-12-24`, `100,000 USDT` cash account, `0.10%` Binance Spot fee, `BarExecutionMode.OhlcPath`), cross-checked untouched on `ETHUSDT`, `SOLUSDT`, and `BNBUSDT`.

---

## 1. Trading Thesis & Pure Document v2.0 Architecture

Crypto spot trend cycles exhibit two distinct structural layers: multi-month volatility-anchored regime floors and shorter-horizon tactical pullbacks. Naive single-Supertrend systems get whipsawed during range-bound consolidations or chase late vertical spikes well above statistical equilibrium.

`newgodev-dual-supertrend-wma-zscore` implements a two-phase finite-state machine (`scan -> manage`) combining four orthogonal built-in BYTEX primitives:

1. **Dual-Horizon Supertrend Regime Alignment (`ind.supertrend`):**
   - **Macro Regime Supertrend (`21 × 5.0 ATR`):** Wide structural ATR floor separating multi-month bull expansions (`direction == +1`) from bear markets (`direction == -1`).
   - **Tactical Supertrend (`14 × 3.0 ATR`):** Confirms active intermediate trend alignment (`direction == +1`) on entry and serves as the responsive reversal trigger during trade management.
2. **Linearly-Weighted Moving Average Macro Structure (`ind.wma` + `ind.slope`):**
   - Requires `close > WMA(200)`, `WMA(50) > WMA(200)`, and positive 18-bar `WMA(200)` slope (`percent: true`) so capital deploys only when finite-window linearly weighted trend structure is rising.
3. **Rolling Statistical Z-Score Expansion Band & Prior-Bar Impulse (`ind.zscore` + `level.prevBar`):**
   - Measures `ind.zscore(42)` (7-day rolling standard-deviation Z-score of `close`) and requires entries to fall inside an anti-chase statistical expansion band **`0.85 <= Z <= 2.35`** with positive 3-bar Z-score acceleration (`ind.slope(3, percent: false) > 0`), preventing both dead-chop entries and parabolic blow-off chasing.
   - Confirms active buyer urgency via a bar-over-bar impulse close (`bars:close > level.prevBar(1):high`).
4. **Risk Controls & Multi-Mechanism Exit Hierarchy (`risk.exit`, `act.trail`, `act.moveStop`, `act.scaleOut`, `act.close`):**
   - **Sizing & Guardrails:** Volatility-normalized `riskPercent` (`2.5%` risked to a `3.0× ATR(14)` initial stop, capped at `90%` balance) gated by `risk.dailyLoss (5%)`, `risk.cooldown (6 bars after any close)`, and `risk.maxPositions (1)`.
   - **Macro Supertrend Trail (`act.trail`):** Armed by `flow.latch` once profit reaches `+1.25R` and gated by `stMacro:direction > 0`, monotonically ratcheting `1.0× ATR(14)` below `stMacro:lower`.
   - **Breakeven Stop Lock (`act.moveStop`):** Locks fee-buffered breakeven (`1.005× avgEntry`) at `+2.0R` via `cond.once`.
   - **Partial Profit Harvest (`act.scaleOut`):** Banks `25%` of the open position at `+2.5R` via `cond.once`, reducing equity volatility while leaving `75%` uncapped for trend continuation.
   - **Tactical Bear-Flip Signal Exit (`act.close`):** Closes the remaining position cleanly on a 2-bar confirmed tactical Supertrend bear flip (`stFast:direction < 0`) paired with negative statistical momentum (`priceZ < -0.25`), exercising both protective stop exits and signal-driven close exits across the 7-year window.

---

## 2. Verified 7-Year Backtest Results (`result.json`)


---

## 3. Exact Reproduction Instructions

All commands run from the `BYTEX-TRADE/bytex` repository root (`.NET 10 SDK`):

```bash
# 1. Validate the Pure Document v2.0 graph (expected: valid, 0 warnings)
dotnet run -c Release --project src/Bytex.Cli -- \
  documents validate examples/community/newgodev-dual-supertrend-wma-zscore/strategy.json

# 2. Run the 7-year Binance Spot BTCUSDT 4h backtest
dotnet run -c Release --project src/Bytex.Cli -- \
  backtest \
  --config examples/community/newgodev-dual-supertrend-wma-zscore/backtest.json \
  --output ./reports
```

- **Committed LF `result.json` SHA-256:** `c179371a0241dd21465b440a8d828571a0e670ae545564f5da5273ef1d4f43ed`

---

## 4. Risks & Limitations

- **Spot Long-Only Exposure:** Generates returns during bull expansions and sits in USDT cash during sustained bear markets; prolonged choppy sideways ranges around `WMA(200)` can produce small stop-out sequences before trend direction resolves.
- **Discrete 4-Hour Bar Execution:** All signals evaluate on 4-hour bar closes under `BarExecutionMode.OhlcPath` with `0.10%` Binance Spot commissions; live deployments should account for intrabar liquidity and spread slippage.

---

## 5. AI Disclosure

AI assistance was used to help draft the Strategy Document v2.0 JSON graph and documentation; all trading rules, node connections, parameters, and reported backtest figures are verified directly against the BYTEX engine.

---

## Verified 7-Year Backtest Results (`BINANCE` Spot, 4h, `100,000.00 USDT`, `0.10%` Fees, `OhlcPath`)

| Asset (`BINANCE` Spot, 4h) | Ending Equity | Net Return | Max DD | PF | Sharpe | Sortino | Closed (`WR`) | Ord/Fill | Exercised Exits | Fees |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: |
| **BTCUSDT (`result.json`)** | **`$240,966.04`** | **`+140.97%`** | `15.98%` | **`1.73`** | `0.72` | `1.17` | `80/80` (`36.2%`) | `226/176` | `close`: `50`, `stop`: `30` | `$19,180.32` |
| ETHUSDT *(untouched check)* | **`$224,425.09`** | **`+124.43%`** | `21.81%` | **`1.64`** | `0.68` | `1.11` | `83/83` (`39.8%`) | `229/188` | `close`: `41`, `stop`: `42` | `$13,629.86` |
| SOLUSDT *(untouched check)* | **`$328,563.40`** | **`+228.56%`** | `15.71%` | **`2.33`** | `0.98` | `1.76` | `60/60` (`50.0%`) | `171/136` | `close`: `35`, `stop`: `25` | `$11,212.56` |
| BNBUSDT *(untouched check)* | **`$306,463.43`** | **`+206.46%`** | `29.23%` | **`2.08`** | `0.63` | `1.32` | `81/81` (`38.3%`) | `227/183` | `close`: `44`, `stop`: `37` | `$17,257.50` |

- **Validator:** `bytex documents validate` → **`valid (0 warnings)`**
- **Determinism:** Two independent `BTCUSDT` runs produced **`0` CSV diffs** (`fills.csv` SHA-256 prefix `cb16eab70368a534`) and identical canonical `result.json` (`JSON_EQ=True`).
- **Committed LF `result.json` SHA-256:** `c179371a0241dd21465b440a8d828571a0e670ae545564f5da5273ef1d4f43ed`
