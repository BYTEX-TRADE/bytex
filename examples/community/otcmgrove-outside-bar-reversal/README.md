# Outside bar reversal

A long-only strategy document (no C#) that buys a **bullish outside bar** when it prints at a fresh low, and bets on a short-term reversal.

## The idea

An outside bar is a bar whose high is above the previous bar's high **and** whose low is below the previous bar's low: it covers the whole range of the bar before it. When such a bar is an up bar that closes in the upper part of its own range, the sellers pushed price to a new low inside the bar and the buyers took it back before the close. That is a rejection of lower prices. The strategy only acts on it where a rejection means something: at a fresh multi-bar low, with price under its short average.

No other open community strategy pull request uses an outside bar (checked against the 131 community strategy pull requests open on BYTEX-TRADE/bytex on 2026-12-16). Several other entries do read the previous bar with `level.prevBar`, for example the inside-bar breakout, but for a different pattern.

## Entry rules (all must hold on the bar close)

1. **Outside bar:** this bar's high > the previous bar's high, and this bar's low < the previous bar's low (`level.prevBar`).
2. **Up bar:** close > open.
3. **Closed high in its range:** (close − low) / (high − low) ≥ `closePos` (default 0.6), so the close is in the top 40 % of the bar.
4. **Fresh low:** this bar's low ≤ the lowest low of the previous `lookback` bars (default 20; the current bar is excluded from that range).
5. **Below the average:** close < SMA(`avgPeriod`) (default 20).
6. **Allowed in:** flat (`onlyWhenFlat`), and no cooldown running (`cooldownBars`, default 10 bars after a losing position closes).

## Market, exit, sizing

| | |
|---|---|
| Market | `bx-market:v2/SIM/BTCUSDT` (simulated venue, spot, cash account) |
| Candles | 1-minute `last` bars; evaluated once per bar close |
| Entry | Market buy of `size` BTC (default 0.25) on the bar close that meets all rules |
| Stop | The outside bar's low, minus `bufferAtr` × ATR(14) (default 0.25) |
| Target | `targetR` × R (default 2), where R is the distance from the fill to the stop |
| Trail | Stop moves to breakeven once the position is 1R in profit |
| Time stop | Closed after `timeStop` bars (default 60) if neither stop nor target was hit |
| Sizing | Fixed `size` in BTC, one position at a time, no leverage, no shorting |

All of these are parameters of `strategy.json`: `lookback`, `avgPeriod`, `closePos`, `bufferAtr`, `targetR`, `timeStop`, `cooldownBars`, `size`.

## Reproduce the run

Engine: commit `a0e400c3438e29dd0839bca6b081491c097606b2` of BYTEX-TRADE/bytex (`main`), .NET SDK 10.0.405.

The data is generated, not stored: the engine's own seeded random walk (seed 7, start price 50000, 1-minute bars from 2025-01-01T00:00Z).

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

The Parquet segment written has SHA-256 `8d2e2f1320f93395402d33a58aa51d4eda611dfa825ec61121c12e805019f747` (the file name is random, the content is not). Then, from the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/otcmgrove-outside-bar-reversal/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/otcmgrove-outside-bar-reversal/backtest.json --output ./reports
```

The Engine writes `reports/otcmgrove-outside-bar-reversal/result.json`; the submitted `result.json` is that file. Running it twice gives the same result apart from the wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`).

## Figures to check in result.json

Starting balances are 1,000,000 USDT and 10 BTC. All money is in **USDT**.

| Figure | Value | Where in `result.json` |
|---|---:|---|
| Orders | 106 | `totalOrders` |
| Fills | 78 | `fills` (length) |
| Positions, all closed | 34 | `trades.totalPositions`, `trades.closedPositions` |
| Winners / losers | 10 / 24 | `trades.winners`, `trades.losers` |
| Ending balance | 999,179.00638493 | `currencies[0].endingBalance` |
| Total P&L | −820.99361507 (−0.082 %) | `currencies[0].totalPnl` |
| Commissions | 907.44267906 | `currencies[0].totalCommissions` |
| Maximum drawdown | 831.78113507 (0.083 % of the start) | `currencies[0].maxDrawdown` |
| Profit factor | 0.199 | `currencies[0].profitFactor` |

## What this does and does not show

This is a working, validated, reproducible example of the document format and of one price-action idea. It is **not** a claim of an edge. On the 5,000-bar random walk it loses 820.99 USDT, and most of that is commissions (907.44 USDT). On a longer catalog from the same generator (`write-sample-catalog ./catalog 20000`) it makes 124 positions (32 winners / 92 losers), 382 orders, 290 fills, and ends at −4,188.99 USDT with 4,282.56 USDT of fees. The parameters were set once, before any run, and were not tuned to either result. On 1-minute bars the average move of a trade is small next to a 0.1 % taker fee, so a fair test of the idea needs real bars on a longer timeframe and an out-of-sample sweep. To try that, point `backtest.json` at a catalog of real bars (`catalog import-csv`, see [the CLI guide](../../../docs/getting-started/cli.md)).

The simulation uses the engine's default fill model, which bounds a fill by the volume of the bar, so some entries fill over more than one bar. That is the engine's behaviour, not something this document asks for.

[Strategy document guide](../../../docs/concepts/documents.md) · [Community strategy rules](../README.md) · [Contribution rules](../../../CONTRIBUTING.md)
