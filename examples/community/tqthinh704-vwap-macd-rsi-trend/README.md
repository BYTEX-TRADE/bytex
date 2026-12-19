# tqthinh704-vwap-macd-rsi-trend

**VWAP Bias with MACD Crossover and RSI Momentum** — an original, long-only, risk-managed BYTEX v2 strategy document combining three classic indicators not used in any other `tqthinh704` submission:

1. **Daily VWAP (`ind.vwap`)** — defines the intraday bullish bias (`bars:close > vwap:value`) and serves as the dynamic stop-loss anchor (`vwap:value`).
2. **MACD (`ind.macd`, 12/26/9)** — momentum crossover trigger (`macd:value` crossing above `macd:signal` confirmed on `barClose`).
3. **RSI (`ind.rsi`, period 14)** — directional momentum filter requiring `rsi > 50` before entry.

## Market & Timeframe

- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (cash netting account, `SIM` venue)
- **Bars:** 1-minute `last` candle series (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** Engine-generated deterministic sample catalog (`20,000` 1-minute bars, `2025-01-01T00:01:00Z` → `2025-01-14T21:20:00Z`)
  - Instrument metadata SHA-256 (`bx-market%3Av2%2FSIM%2FBTCUSDT.json`): `1609235DB73FE2F6091842C8EE0A6834E39D9E16F8C3A51E27835F711CB1FE3A`
  - Bar range metadata SHA-256 (`f67ce18995ae4e3b8e11fdb6015cea00.json`): `D7781396A9FDE9017009B3ED0918E598D92B8182CC5A4C3650E2A78ED3074C97`
  - Bar parquet SHA-256 (`46621d87604b4db791b0322c1a44fc87.parquet`): `360B9BAB76D6EE772094F9DE76EE802E5F94C6B0740561AF6C1CFC764D760B93`
- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`

## Entry, Sizing & Risk Rules

- **Entry (all required while flat in `entry` phase):**
  - `bars:close > vwap:value` (trading above daily VWAP)
  - `rsi:value > 50` (bullish momentum)
  - `macd:value` crosses above `macd:signal` (`confirm: barClose`)
  - `risk.cooldown` (`20` bars after losing trade, `afterAnyClose: false`)
  - `risk.dailyLoss` (`3%` of balance daily loss circuit breaker)
- **Position sizing:** `riskPercent` = `1%` of balance per trade using `vwap:value` as initial stop anchor and `atr(14)`, capped at `25%` of balance (`onlyWhenFlat: true`).
- **Exit (`risk.exit`):**
  - Stop loss anchored at `vwap:value` with `1.5 × ATR(14)` buffer
  - Take profit at `2.0R`
  - Breakeven trailing stop enabled after `+1.0R`
  - Time stop at `360` bars (6 hours)
  - Repeat enabled (`entry → manage` on `buy:filled`, `manage → entry` on `protect:closed`)

## Verified Results (2x Deterministic Backtest — `EXACT MATCH`)

Two independent runs produced identical `result.json` payloads (ignoring wall-clock `runStarted`, `runFinished`, `elapsedSeconds`). Note that `SIM` logs three informational reduce-only stop resize messages during partial fills (`bookDepth` / `partialFills` simulation enabled, `barVolumeShare: 0.10`), and `faultedStrategies` is `[]`. At end of window, 1 position remains open (`0.288895 BTC`, unrealized PnL `+391.05 USDT`).

| Metric | Value |
| --- | --- |
| Validation | `valid (0 warnings)` |
| Starting balance | `100,000.00 USDT` |
| Ending cash / open BTC | `80,841.11 USDT` / `0.288895 BTC` |
| Total PnL (realized + unrealized, after fees) | **`+8,188.12 USDT` (`+8.19%`)** |
| Realized / Unrealized PnL | `+7,797.07 USDT` / `+391.05 USDT` |
| Total commissions (fees) | `3,394.87 USDT` (`3394.87469273`) |
| Orders / Positions | `232` orders / `66` positions (`65` closed, `1` open) |
| Win rate (closed trades) | `64.6%` (`42` winners, `23` losers) |
| Avg position duration | `04:10:40.6153846` |
| Max drawdown | `1,168.02 USDT` (`1.17%`) |
| Sharpe ratio | `10.76` (`10.761859613558041`) |
| Sortino ratio | `26.50` (`26.504829116556873`) |
| Profit factor | `2.83` (`2.8291901227707426`) |
| Expectancy | `120.37 USDT` (`120.36965368138462`) |

*Note: Results are on the Engine's synthetic 20,000-bar sample BTCUSDT catalog (trending regime) and do not imply live-market returns.*

## Reproduce

From repository root at commit `a0e400c3438e29dd0839bca6b081491c097606b2`:

```sh
# 1. Generate the deterministic 20,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate strategy document against catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tqthinh704-vwap-macd-rsi-trend/strategy.json \
  --catalog ./catalog

# 3. Run backtest (writes ./reports/tqthinh704-vwap-macd-rsi-trend/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tqthinh704-vwap-macd-rsi-trend/backtest.json \
  --output ./reports
```
