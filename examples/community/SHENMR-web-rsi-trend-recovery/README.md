# RSI trend recovery — drawdown-controlled trend continuation

Long-only cash BTCUSDT strategy for the Bytex engine (JSON document format),
15-minute completed candles. It buys an RSI momentum recovery inside a
confirmed uptrend, only when the trailing week is also up and the planned
target move covers estimated fees several times over, and exits on an ATR
stop, a 1.5R target, breakeven after 1R, or a time stop.

**Honest positioning up front:** on real Binance BTCUSDT data this strategy
loses money in absolute terms in both windows tested (2025: -0.52%;
2026 year-to-date: -2.94%). It is submitted as a *drawdown-control* design,
not a profitable system: in both windows it lost far less than buy-and-hold
(-6.33% and -43.77% respectively) and kept maximum drawdown at 1.35% /
3.15%. The loss reduction comes mostly from trading rarely (16 and 24
positions; BTC held during roughly 1% of bars) and from the 25% notional
cap, not from a demonstrated signal edge: profit factor is below 1 in both
windows (0.80 / 0.36). No profitability is claimed.

Iteration disclosure: an earlier version without the two entry filters
below (7-day ROC gate, fee-coverage floor) was backtested first on the same
two windows (-2.90% / -9.06%, max drawdown 3.24% / 9.63%). The filters were
then selected with a Python replica simulator and re-run in the engine;
both windows were inspected during selection, so neither is an untouched
holdout and the improvement should be read as in-sample. Sensitivity checks
around the filter constants kept the PnL/drawdown improvement but often
lost the profit-factor improvement, so the constants are not finely tuned
optima. All figures below are the engine's own output.

AI disclosure: designed and revised with AI assistance (Codex / Muse);
the account owner ran, reviewed and submits it.

## Entry and risk rules

On a completed 15-minute bar, all conditions must hold:

1. RSI(14) crosses from at/below 45 to above 45.
2. EMA(60) above EMA(200), and close above EMA(60).
3. ADX(14) above 25 (trend-strength gate).
4. ROC(672) above 0 — close higher than 7 days (672 bars) ago. This also
   sets the warmup: no entry is possible in the first 672 bars.
5. Fee-coverage floor: `300 x ATR(14) >= close`. With a 2xATR stop, a 1.5R
   target and a 0.1%-per-fill fee, this is exactly "planned target move
   (3 x ATR) at least 5x the estimated round-trip fees (2 x 0.001 x
   close)". It rejects low-volatility setups whose target cannot pay for
   their own fees. Recompute the 300 factor if stop, target or fee changes.
6. Stop price `S = close - 2 x ATR(14)` is positive.
7. Not in the 12-bar post-exit cooldown.

Market buy with `onlyWhenFlat: true`. The same explicit stop price `S`
feeds both risk sizing and the protective stop with zero offset, so ATR is
not double-counted. Intended stop risk is **0.5% of free quote balance**
(parameter maximum 0.5%) with a **25% notional capital ceiling** (parameter
maximum 25%); in practice the notional cap binds first at these stop
distances. Fees, gaps and slippage can exceed the intended budget.
No leverage, shorts, pyramiding, averaging down, grid or martingale.

Exits: fixed **1.5R** target; stop moved to breakeven after a bar-close
gain of 1R; **48-bar (12-hour) time stop**; **12-bar (3-hour) cooldown**
after every exit.

Originality: EMA ordering is only a regime filter — the entry event is the
RSI recovery cross, unlike the shipped EMA-cross example. No
breakout/channel/VWAP/z-score mean reversion. The ADX gate restricts
entries to strong-trend regimes, and the fee-coverage floor is an explicit
cost-aware entry condition rather than another price pattern.

## Data

Real BTCUSDT 15-minute klines from Binance's public market-data endpoint
(`data-api.binance.vision`, no account or key required), converted to
close-stamped UTC CSVs included in `data/`:

| Window | File | Bars | Coverage (close-stamped UTC) | sha256 |
|---|---|---|---|---|
| 2025 | `data/btcusdt-15m-binance-2025.csv` | 35,040, no gaps | 2025-01-01T00:15Z to 2026-01-01T00:00Z | `8a3491ae0f3b197f85f403ee9be8ece8d199a661d5d22567ce481e6b250ca355` |
| 2026 YTD | `data/btcusdt-15m-binance-2026ytd.csv` | 34,656, no gaps | 2026-01-01T00:15Z to 2026-12-28T00:00Z | `1101f0e4c9653bb032f70a37537d80abba087d7791c02b0901e21c2469748fbc` |

`strategy.json` sha256:
`7a5e00ea561d8ec57c5b32ef658789e49898d293fd01718c66ed44220ac798d9`.

## Backtest configuration

`backtest.json` (2025) and `backtest-2026.json` (2026 YTD): SIM cash
account, **10,000 USDT / 0 BTC** starting balance, fee **0.001 of notional
per fill**, `ohlcPath` bar execution, fill seed 42, zero slippage
probability/latency, limit-fill probability 1, market-stop rejection on,
no parameter overrides. Engine commit `0cc833d`, .NET SDK 10.0.405.
Document validation: `valid (0 warnings)`, with and without catalog.

## Results (engine output, USDT)

| Figure | 2025 | 2026 YTD |
|---|---|---|
| Orders / positions | 50 / 16 (all closed) | 75 / 24 (all closed) |
| Win rate | 31.2% (5W / 11L) | 25.0% (6W / 18L) |
| Ending balance | 9,948.44 | 9,706.16 |
| PnL | **-51.56 (-0.52%)** | **-293.84 (-2.94%)** |
| Fees | 79.85 | 117.79 |
| Max drawdown | 135.30 (1.35%) | 314.65 (3.15%) |
| Profit factor / expectancy | 0.80 / -3.22 | 0.36 / -12.24 |
| Avg duration | 4h59m | 4h01m |
| BTC buy-and-hold, same window | -6.33% | -43.77% |

`result.json` is the engine result for the 2025 configuration;
`result-2026.json` for the 2026 configuration. Reviewer check figures:
2025 ends at 9,948.44 USDT with max drawdown 135.30 USDT; 2026 YTD ends
at 9,706.16 USDT with max drawdown 314.65 USDT.

## Reproduce

From the repository root, with this directory placed at
`examples/community/SHENMR-web-rsi-trend-recovery/`:

```sh
dotnet build
dotnet run --no-build --project src/Bytex.Cli -- documents validate --document examples/community/SHENMR-web-rsi-trend-recovery/strategy.json
dotnet run --no-build --project examples/Bytex.Examples -- write-sample-catalog examples/community/SHENMR-web-rsi-trend-recovery/catalog-15m 1
dotnet run --no-build --project src/Bytex.Cli -- catalog import-csv --path examples/community/SHENMR-web-rsi-trend-recovery/catalog-15m --file examples/community/SHENMR-web-rsi-trend-recovery/data/btcusdt-15m-binance-2025.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider --timestamp-format iso --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
dotnet run --no-build --project src/Bytex.Cli -- backtest --config examples/community/SHENMR-web-rsi-trend-recovery/backtest.json --output ./reports
```

For the 2026 window, repeat the catalog steps with `catalog-2026` and
`data/btcusdt-15m-binance-2026ytd.csv`, then run `backtest-2026.json`.
