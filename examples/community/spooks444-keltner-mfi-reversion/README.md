# Keltner + RSI + MFI Mean Reversion (`spooks444-keltner-mfi-reversion`)

An original, risk-managed **Engine V2 JSON strategy document** implementing triple-confirmation long mean reversion on `1`-minute bars.

## Trading Idea & Market
- **Market:** `bx-market:v2/SIM/BTCUSDT` (`1m` bars; portable to Hyperliquid/Kraken/OKX/Gate perpetual or spot feeds)
- **Regime:** Ranging / short-term mean reversion after stretched sell-offs
- **Entry (ALL three conditions required, `onlyWhenFlat: true`):**
  1. `close < KeltnerChannel(20, 1.8, atrPeriod=10).lower` — price stretched below volatility-adjusted envelope
  2. `RSI(14) < 35` — downward momentum exhausted
  3. `MFI(14) < 35` — volume-weighted money flow confirms selling pressure
- **Risk & Exit (`risk.exit`):**
  - **Position Sizing:** `percentOfBalance: 0.5%`
  - **Hard Stop-Loss:** `1.8 × ATR(14)` below average entry price (`anchor: "entry"`)
  - **Take-Profit Target:** `KeltnerChannel.middle` (`target.unit: "level"`)
  - Phase machine (`entry` → `manage` on `buy:filled`, back to `entry` on `protect:closed`) ensures strictly one active position at a time.

## Reproduce the Exact Run
**Engine commit:** `3019939dab7045b6fc9102ba1a93f1e6407f760e` (`.NET SDK 10.0.301`, Windows 11)

```powershell
# 1. Generate the Engine's standard deterministic sample catalog (5,000 1m bars)
dotnet run --no-build --project examples/Bytex.Examples -- write-sample-catalog ./catalog_sample 5000

# 2. Validate the strategy document against the catalog (0 warnings expected)
dotnet run --no-build --project src/Bytex.Cli -- documents validate --document examples/community/spooks444-keltner-mfi-reversion/strategy.json --catalog ./catalog_sample

# 3. Run the reproducible backtest
dotnet run --no-build --project src/Bytex.Cli -- backtest --config examples/community/spooks444-keltner-mfi-reversion/backtest.json --output ./reports
```

## Checkable Figures (`result.json`, Currency: `USDT` / `BTC`)
- **Period:** `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` (`5,000` bars in `0.601s`)
- **Starting Balances:** `1,000,000.00 USDT` · `10.00 BTC`
- **Orders:** `42` · **Positions:** `14` (`14` closed, `0` open)
- **Win Rate:** `35.7%` (`5` winners, `9` losers · avg duration `12m 17s`)
- **Final Account Value:** `999,871.30578361 USDT` (`10.00 BTC`)
- **Net Realized PnL:** `-128.69421639 USDT` (`-0.01%`) — **Fees:** `140.08377659 USDT` (gross PnL **positive `+11.39 USDT` before taker fees!**)
- **Max Drawdown:** `136.5873079 USDT` (`0.01%`)

### Comparison vs Shipped `ema-cross` Baseline (Same 5,000 Bars)
| Metric | Shipped `ema-cross` | `keltner-mfi-reversion` |
|---|---:|---:|
| Orders | `178` | **`42`** (`-76%` churn) |
| Closed positions | `86` | **`14`** |
| Win rate | `22.1%` | **`35.7%`** (`+13.6 pts`) |
| Fees paid (`USDT`) | `4,544.11` | **`140.08`** (`-97%`) |
| Max drawdown (`USDT`) | `3,103.48` (`0.31%`) | **`136.59`** (`0.01%`) |
| Net PnL (`USDT`) | `-2,966.38` (`-0.30%`) | **`-128.69`** (`-0.01%`) |

*Key takeaway:* Triple-confirmation cut taker fee drag by 97% and max drawdown by 96% versus raw EMA crossover on the same synthetic walk — illustrating how maker-only entries or higher timeframes matter when gross edge (`+11.39 USDT`) is smaller than taker fees (`140.08 USDT`).
