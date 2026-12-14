# TWAP OBV-WMA Pullback Accumulator (`zoe-leaf-twap-obv-wma-accumulator`)

A pure **BYTEX Strategy Document v2 (`strategy.json`)** — no C# compilation required — that combines **WMA trend structure**, **On-Balance Volume (OBV) accumulation slope**, and **fast-WMA pullback reclaim** entries with native **TWAP order slicing**, **risk-percentage sizing bounded by an account ceiling**, **loss-cooldown and daily-loss guardrails**, **ATR-buffered trailing exits**, and a **two-phase state machine** (`entry` ↔ `manage`).

---

## Trading Idea & Node Graph

### 1. Entry Conditions (`entry` phase)

All conditions must hold on a closed bar before submitting a new long order (`onlyWhenFlat: true`):

1. **Trend Structure (`ind.wma` + `ind.slope`)**:
   - `WMA(36) > WMA(144)` (`trendUp`)
   - `Slope(WMA(144), lookback = 15) > 0` (`slowRising`)
2. **Volume Accumulation (`ind.obv` + `ind.slope`)**:
   - `Slope(OBV, lookback = 15) > 0` (`obvRising`) — confirms positive net buying volume over the lookback window.
3. **Pullback Reclaim Trigger (`cond.cross`)**:
   - `Close` crosses above `WMA(36)` (`reclaimFast`, confirmed on `barClose`).
4. **Momentum & Risk Guardrails (`ind.rsi`, `risk.cooldown`, `risk.dailyLoss`)**:
   - `RSI(14) < 66` (`rsiOk`) — avoids chasing overextended spikes.
   - `risk.cooldown` (`20` bars after a losing trade, `afterAnyClose: false`).
   - `risk.dailyLoss` (`1,500 USDT` daily loss circuit breaker).

### 2. Execution & Position Sizing (`act.order`)

- **Risk-Based Sizing with Ceiling**: `mode = "riskPercent"` risks `0.8%` of free quote balance (`USDT`) to the `supportRange:low` stop anchor, capped by `maxPercentOfBalance = 25%` so a tight local support range can never over-commit the account.
- **Native TWAP Order Slicing (`work.algorithm = "twap"`)**: slices each entry evenly across `horizonMinutes = 4` minutes (`intervalMinutes = 1` → 4 child market slices `...-E1` through `...-E4`) to reduce single-bar participation impact while reporting one logical order and average fill price to the strategy graph.

### 3. Exit & Phase Management (`risk.exit` + `phases`)

- On `buy:filled`, the strategy transitions from `entry` to `manage`; on `protect:closed`, it transitions back to `entry` (`repeat.enabled = true`).
- **Protective Stop**: anchored at `level.range(lookback = 48, excludeCurrent = true).low` minus `1.5 × ATR(24)`.
- **Profit Target**: `2.4R` above average entry (`anchor = "averageEntry"` so all TWAP slices are averaged cleanly).
- **ATR Trailing Stop**: once profit reaches `+1.0R`, trails `2.5 × ATR(24)` behind closed bars and never loosens.
- **Time Stop**: exits any remaining open position after `240` bars (`4` hours).

---

## Market, Dataset & Backtest Configuration

- **Engine Commit**: `a0e400c` (`BYTEX 0.11.0`, `.NET 10`)
- **Market / Timeframe**: `bx-market:v2/SIM/BTCUSDT` (Spot, `1`-minute bars: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset**: Deterministic synthetic random-walk catalog generated directly by `examples/Bytex.Examples` (`TestData.RandomWalkBars`, default `seed = 7`, `startPrice = 50000`, `10000` bars covering `2025-01-01T00:01:00Z` to `2025-01-07T22:40:00Z`). No external downloads or subscriptions required.
- **Venue & Cost Model**: `SIM` (`Cash`, `Netting`), starting balances `100,000 USDT` + `1 BTC`, instrument maker/taker fees `0.10%` / `0.10%` (`MakerTakerFeeModel`), `barExecution = ohlcPath`, `probFillOnLimit = 1.0`, `probSlippage = 0.0`, `fillModelSeed = 42`, `rejectStopOrdersAtMarket = true`, default `FillSizing = AvailableSize` (`BarVolumeShare = 0.10`).

---

## Exact Commands to Validate & Reproduce

Run all commands from the repository root:

```bash
# 1. Validate the strategy document (same check as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/zoe-leaf-twap-obv-wma-accumulator/strategy.json

# 2. Generate the deterministic 10,000-bar sample catalog (seed = 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000

# 3. Validate with catalog and live-mode rules (0 warnings)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/zoe-leaf-twap-obv-wma-accumulator/strategy.json \
  --catalog ./catalog \
  --environment live

# 4. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/zoe-leaf-twap-obv-wma-accumulator/backtest.json \
  --output ./reports
```

The Engine writes `reports/zoe-leaf-twap-obv-wma-accumulator/result.json` (committed verbatim as `result.json` in this directory).

---

## Reproducible Verification Figures

All monetary figures are settled in **USDT** (`BTC` starting and ending balances remain `1.00 BTC`):

| Metric | Value | Currency / Unit |
| --- | ---: | --- |
| Document validation (`default`, `--catalog`, `--environment live`) | `valid (0 warnings)` | status |
| Bars processed (`iterations`) | `10,000` | 1-minute bars |
| Faulted strategies | `0` | count |
| Total orders (incl. TWAP parent + 4 child slices per entry) | `250` | orders (`0` rejected/denied) |
| Total fills | `189` | fills |
| Closed / open positions | `34` / `0` | positions |
| Win rate (winners / losers) | `73.5%` (`25` / `9`) | percent / count |
| Average trade duration | `02:57:28` | hh:mm:ss |
| Starting balance | `100,000.00` | USDT |
| Final account value (`endingBalance`) | `102,697.75452947` | USDT |
| Net realized PnL | `+2,697.75452946` (`+2.70%`) | USDT |
| Total commissions paid | `1,722.20185318` | USDT |
| Maximum drawdown | `464.56361567` (`0.46%`) | USDT |
| Sharpe / Sortino ratio | `14.81` / `42.94` | annualized |
| Profit factor / Expectancy | `3.63` / `+79.35` | ratio / USDT per trade |

### Intra-Bar Order Sensitivity Check (`HighFirst` vs `LowFirst`)

Re-running `backtest.json` with `barExecution` switched to `highFirst` and `lowFirst` produced identical outcomes across all three modes (`250` orders, `34` closed positions, `73.5%` win rate, `102,697.75` USDT ending balance, `464.56` USDT max drawdown), confirming zero reliance on assumed intra-bar High/Low path ordering.
