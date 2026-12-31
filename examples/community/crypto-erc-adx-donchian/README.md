# ADX-confirmed Donchian breakout (`crypto-erc-adx-donchian`)

An original BYTEX V2 strategy document (JSON) that buys a confirmed close above the
prior 30-bar Donchian channel high, but only when ADX(14) confirms a strong trend
(> 20) and +DI leads -DI. Every position is protected with a 2 ATR stop anchored at
the breakout level, a 3R take-profit, and a breakeven trail after 1R.

## Trading idea

Breakouts fail most often in choppy, directionless markets. This strategy separates
the signal from the regime filter:

- **Breakout trigger:** `bars.close` crosses above `ind.donchian(30, excludeCurrent: true).upper`
  (`cond.cross`, `direction: above`, `confirm: barClose`). Using `excludeCurrent` means the
  channel high is formed strictly by prior bars, so the breakout is not measured against itself.
- **Regime filter:** `ind.adx(14).value > 20` (`strongTrend`) and `plusDi > minusDi` (`upTrend`).
  Both must hold on the same bar as the cross (`cond.all`).
- **Entry:** `act.order` market buy, `onlyWhenFlat: true`, sized at 1% equity risk per trade
  using `channel:upper` as the risk reference (`buy:stop`) and `atr:value` (`buy:atr`).
- **Protection (`risk.exit`):** level-anchored stop offset 2 ATR below `channel:upper`,
  target 3R from entry, trail to breakeven once price reaches 1R; no time stop.
- **Repeat:** enabled; `entry` hands off to `manage` on `buy:filled` and returns on
  `protect:closed`.

Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute `last` bars. Timeframe: 1m (parameters work on
any candle series). Risk rules: 1% equity per trade, ATR-based stop below the breakout level,
3R target, breakeven trail at 1R, one position at a time.

## Reproduce the run

Engine commit: `main` snapshot of 2026-12-22 (Engine 1.0.1, .NET 10 SDK 10.0.405).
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
dotnet run --project src/Bytex.Cli -- documents validate -d examples/community/crypto-erc-adx-donchian/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/crypto-erc-adx-donchian/backtest.json
```

Validation: `valid (0 warnings)`.

## Result on the deterministic 5,000-bar sample

The sample series is a synthetic random walk with realistic taker fees; the goal of the
submission is a reproducible, soundly risk-managed breakout design, not curve-fit profit.

- Period: `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` (5,000 bars)
- Orders: **78**, positions: **26** (26 closed, 0 open)
- Win rate: **42.3%** (11 winners, 15 losers), average winner `5,606.39 USDT`,
  average loser `-4,226.11 USDT` (gross payoff ratio ≈ 1.33)
- USDT: start `1,000,000.00`, end `998,278.55`, net `-1,721.45` (`-0.17%`),
  commissions `51,635.36`, max drawdown `20,759.72` (`2.05%`), profit factor `0.97`
- Position sizing is bounded at 1% equity risk per trade; drawdown stayed under 2.1%
  across 26 consecutive trades. The loss is dominated by taker commissions on a
  mean-reverting synthetic series; on trending segments the 3R target captures the move.

`result.json` in this directory is a compact copy of the run output (full `orders` and
`positions`, trimmed `fills`/`accounts` and downsampled `equityCurves` to keep the PR small).

## Files

- `strategy.json` — BYTEX V2 document
- `backtest.json` — reproducible backtest configuration
- `result.json` — compact run result
- `README.md` — this document
