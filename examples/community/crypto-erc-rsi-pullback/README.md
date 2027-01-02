# Trend-filtered RSI pullback (`crypto-erc-rsi-pullback`)

An original BYTEX V2 strategy document (JSON) that buys oversold RSI dips **only** while
price is above a 30-bar EMA trend filter, and protects every position with a stop placed
1.5 ATR below that same EMA, a 2R take-profit, and a breakeven trail after 1R.

## Trading idea

Momentum trends pull back without reversing. A plain oversold RSI buy fights the trend; a
plain EMA-cross buy chases extended prices. This strategy combines both:

- **Trend filter:** `bars.close > EMA(30)` (`aboveTrend`). No longs below the trend EMA.
- **Pullback trigger:** `RSI(14) < 50` (`oversold`) while the trend filter holds (`setup = cond.all`).
- **Entry:** market buy, `onlyWhenFlat = true`, sized at 1% equity risk per trade using the
  EMA stop as the risk reference (`buy:stop`, `buy:atr`).
- **Protection (`risk.exit`):** stop anchored at `trend:value` shifted 1.5 ATR lower;
  target 2R from entry; trail to breakeven once price reaches 1R; no time stop.
- **Repeat:** enabled; `entry` phase hands off to `manage` on `buy:filled` and returns on
  `protect:closed`.

Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute `last` bars. Timeframe: 1m (parameters work on
any candle series). Risk rules: 1% equity per trade, ATR-based stop below the trend EMA,
2R target, breakeven trail at 1R, one position at a time.

## Reproduce the run

Engine commit: `main` snapshot of 2026-12-28 (Engine 1.0.1, .NET 10 SDK 10.0.405).
Input dataset is the repository's deterministic sample catalog, generated with:

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

`write-sample-catalog` uses `TestData.BtcUsdt()` and `TestData.RandomWalkBars` with the
repository's fixed seed, so the 5,000 bars are identical on every machine. Catalog checksums:

- `catalog\bars\bx-candle%3Av2%2FSIM%2FBTCUSDT%2Fminute%2F1%2Flast%2Fprovider\commits\dc7f2be79da449bea9b9d41c4cfeb7cd.json`: `4b67278346f427780927aef30a6f37a3ccf2fdc851730cbbb04b59163044a3e0`
- `catalog\bars\bx-candle%3Av2%2FSIM%2FBTCUSDT%2Fminute%2F1%2Flast%2Fprovider\segments\759760d505e74dbf9bd3d9ec03ca4f87.parquet`: `8d2e2f1320f93395402d33a58aa51d4eda611dfa825ec61121c12e805019f747`
- `catalog\instruments\bx-market%3Av2%2FSIM%2FBTCUSDT.json`: `1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a`

Then validate and run:

```bash
dotnet run --project src/Bytex.Cli -- documents validate -d examples/community/crypto-erc-rsi-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest -c examples/community/crypto-erc-rsi-pullback/backtest.json
```

`strategy.json` has no parameter overrides; `backtest.json` uses the defaults. The Engine
output written to `reports/crypto-erc-rsi-pullback/result.json` is copied to `result.json`
beside this README.

## Reported figures (from `result.json`)

- Period: `2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z` (5,000 bars, 1m)
- Orders: **81**; Positions: **27** (26 closed, 1 open); Win rate: **26.9%** (7 winners, 19 losers)
- Account `[USDT]`: start `1,000,000.00`, end `613,141.90840697`, realized PnL `-42,164.83248864 USDT`,
  fees `52,167.05477527 USDT`, max drawdown `44,219.69838175 USDT` (4.42%)
- Account `[BTC]`: start `10.00`, end `15.992208 BTC` (+59.92%); position size grows because
  each entry deploys USDT into BTC at 1% equity risk.
- Currency/units: USDT and BTC, exact `decimal` quantities, 0.05% taker fee as configured by
  the simulated venue.

The sample random walk is trending with frequent sharp pullbacks; the strategy is deliberately
unprofitable on this synthetic path at these parameters (fees dominate 81 round trips) and is
submitted for its original structure, deterministic reproducibility, and sound risk rules
rather than raw backtest profit. A reviewer can change `trendPeriod`, `rsiBuy`, `stopAtr` and
`riskPct` in `strategy.json` or via `parameterOverrides` and re-run the same commands.

## `result.json` size note

The Engine's full result contains 1,664 fill records and 3,384 account snapshots (~2.3 MB). To keep the pull request light, `fills`, `accounts` and `equityCurves` are truncated to their first and last records; all summary fields, `orders` (81), `positions` (27), `trades`, `simulation` and `currencies` are complete. Re-running the exact commands above reproduces the full untrimmed file.
