# Visona Trend Pullback Reclaim

## Idea
A long-only, trend-filtered pullback strategy for BTCUSDT. It trades only when a fast EMA is above a slow EMA (uptrend), waits for price to reclaim the fast EMA on a bar close, and filters entries with an RSI momentum band and proximity to the slow EMA. Risk is managed with ATR-based risk sizing, an ATR stop below the fast EMA, a 2.5R target, and a breakeven trail after 1R.

## Market, Timeframe & Data
- Instrument: `bx-market:v2/SIM/BTCUSDT`
- Candle series: 1-minute last price (provider)
- Engine commit: `0cc833d`
- Data: generated local sample catalog in `./catalog` (synthetic SIM BTCUSDT). Reproduce the catalog from the repository root with:
  `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000`

## Entry Conditions
- Fast EMA (`fastPeriod=20`) > Slow EMA (`slowPeriod=50`)
- Close crosses above Fast EMA with `confirm: barClose`
- RSI(14) between `rsiMin=48` and `rsiMax=72`
- Distance between Close and Slow EMA is less than `maxDistPct=2.0%`

## Risk & Exit Rules
- Position sizing: `riskPercent = 0.75%` per trade
- Stop: Fast EMA level minus `1.5 x ATR(14)`
- Target: `2.5R`
- Trail: move stop to breakeven after `1R`
- Time stop: none (`timeStopBars=0`)
- Only long, only when flat

## Reproduce the Backtest
From the repository root:

```powershell
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document ./examples/community/laiba73-visona-trend-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config ./examples/community/laiba73-visona-trend-reclaim/backtest.json --output ./reports
```

The engine writes `reports/laiba73-visona-trend-reclaim-01/result.json`; a copy is submitted as `result.json` in this folder.

## Result Summary (from result.json)
- Run ID: `laiba73-visona-trend-reclaim-01` (BACKTESTER-001)
- Iterations: 10,000 in 4.999s
- Orders: 153
- Positions: 51 (51 closed, 0 open)
- Win rate: 25.49% (13 winners, 38 losers)
- Average position duration: 00:50:54.1176470
- USDT account:
  - Starting balance: 1,000,000 USDT
  - Ending balance: 940,474.87704483 USDT
  - Total PnL: -59,525.12295517 USDT (-5.95%)
  - Realized PnL: -59,525.12295517 USDT; Unrealized: 0 USDT
  - Fees: 98,164.75793726 USDT
  - Max drawdown: 60,311.07055078 USDT (6.03%)
  - Sharpe: -17.33; Sortino: -12.48; Profit factor: 0.44; Expectancy: -1,167.16 USDT
- BTC account: start 10.00 BTC, end 10.00 BTC, PnL 0.00 BTC (unused)

### Honest Note
On the synthetic sample catalog, the strategy is net negative after fees (-5.95%) with a 25.49% win rate. This is expected on random-walk synthetic prices and high fee drag. The submission demonstrates original strategy logic, complete risk wiring (ATR stop, 2.5R target, 1R breakeven trail), clean validation, and deterministic/reproducible execution. Rerunning the same config produced identical fills, order IDs, balances, and drawdown.

## Validation
- `documents validate --catalog ./catalog`: **valid (0 warnings)**
- Backtest executes cleanly with no faulted strategies.