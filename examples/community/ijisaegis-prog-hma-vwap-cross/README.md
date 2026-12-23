# HMA-VWAP Momentum Cross (`ijisaegis-prog-hma-vwap-cross`)

## Trading Idea & Design
- **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT`, 1-minute `last` bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Indicators:**
  - `ind.hma` (Hull Moving Average, `period = 21`)
  - `ind.vwap` (Session/daily resetting Volume-Weighted Average Price)
- **Entry Condition:** Triggers a long market buy when `HMA(21)` crosses above daily `VWAP` (`cond.cross`, `direction: "above"`), gated by `onlyWhenFlat: true` so positions never stack.
- **Position Sizing & Risk Rules:**
  - Fixed size `0.02 BTC` per entry (`act.order`).
  - Bracket protection via `risk.exit`: `0.8%` stop-loss and `1.6%` take-profit target (`trail: false`, `timeStopBars: 0`).

## Input Dataset & Engine Version
- **Engine:** BYTEX `v1.0.1` (`main`)
- **Dataset:** Synthetic 5,000 one-minute bars (`2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z`) generated deterministically with `Bytex.Examples` (`RandomWalkBars`, `startPrice = 50000`, `seed = 7`).
- **Starting Balances:** `1,000,000 USDT`, `10 BTC` on simulated `cash` venue `SIM`.

## Reproduce the Run
From the repository root:
```sh
# 1. Generate the deterministic synthetic sample catalog (5,000 bars, seed = 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ijisaegis-prog-hma-vwap-cross/strategy.json \
  --catalog ./catalog

# 3. Run the backtest (writes ./reports/ijisaegis-prog-hma-vwap-cross/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ijisaegis-prog-hma-vwap-cross/backtest.json \
  --output ./reports
```

## Backtest Result Summary (`result.json`)
- **Iterations:** `5,000` bars (`3.712s`)
- **Orders / Positions:** `15` orders | `5` positions (`4` closed, `1` open; `2` winners, `2` losers, `50.0%` win rate)
- **Ending Balances:** `998,859.0174458 USDT`, `10.02 BTC`
- **PnL (USDT):** Realized `+6.5242458 USDT`, Unrealized `+2.9754 USDT`, Total `+9.4996458 USDT`, Fees `9.6203542 USDT`
- **Risk Metrics (USDT):** Max drawdown `28.1893468 USDT`, Sharpe `2.35`, Sortino `4.61`, Profit factor `1.36`, Expectancy `1.92`
