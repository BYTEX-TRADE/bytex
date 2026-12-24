# Swing sweep pin-bar reversal (JSON community strategy)

Author: Ygz-amaya
Engine: BYTEX 1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`
Document format: strategy document schema version 2.0

## Idea

A long-only price-action reversal. Support is the last confirmed swing low (`level.swing`, strength 5). When a bar's low trades below that swing low, sellers have pushed under recent support; the strategy treats this as a sweep and arms itself (`flow.latch`). While armed, it buys on the first bullish pin bar, a candle with a long lower wick and a small body, provided that candle closes back above the swing low and the double EMA (DEMA 50) is not falling steeply. The pin bar is the confirmation that buyers absorbed the sweep.

The latch is reset when the entry phase is entered again, so each trade needs a fresh sweep.

Why a pin bar and not an engulfing candle: in this generated dataset each bar opens at the previous bar's close, so a bullish body starts exactly where the previous bearish body ended and can never engulf it. A check with the engulfing pattern alone placed 0 orders over the 5,000 bars, while the pin bar alone placed orders.

## Market and timeframe

- Market: `bx-market:v2/SIM/BTCUSDT` (simulated spot, cash account, long-only)
- Input: one-minute bars, `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: default `barClose`

## Entry conditions (all on the same bar close)

1. Armed: some earlier bar in the current entry phase had `low < swing low` (`swept` sets `armed`).
2. The current bar is a bullish pin bar (`cond.pattern.pinBar`, wick ratio at least 0.6, body at most 0.35 of the range).
3. The close is back above the swing low (`reclaimed`).
4. DEMA(50) slope over 10 bars is greater than -2 price units per bar (`notFalling`), so it does not buy into a steep decline.
5. The loss cooldown is not active: `flow.gate` passes the entry only while `risk.cooldown` is ok (20 bars after a losing close).
6. The strategy is flat (`onlyWhenFlat: true`).

Entry order: market buy.

## Exit conditions

- Protective stop: 1.5 x ATR(14) below the entry fill.
- Profit target: 1.5R.
- Trail: after 1R of profit the stop moves to breakeven.
- Time stop: 120 bars.

## Position sizing and risk rules

- Size: 10% of the free USDT balance per trade (`percentOfBalance`).
- One position at a time, long-only, every position has a stop, 20-bar cooldown after a losing trade.

## Parameters

| Name | Default | Meaning |
|---|---:|---|
| swingStrength | 5 | Bars on each side that confirm a swing pivot |
| demaPeriod | 50 | DEMA period |
| slopeLookback | 10 | Lookback for the DEMA slope |
| slopeFloor | -2 | Minimum DEMA slope (price per bar) allowed for entries |
| stopAtr | 1.5 | Stop distance in ATR(14) multiples |
| targetR | 1.5 | Profit target in R |
| allocPct | 10 | Position size as % of free USDT balance |
| cooldownBars | 20 | Bars to pause entries after a losing trade |
| timeStop | 120 | Bars before a time exit |
| pin wickRatio / bodyMax | 0.6 / 0.35 | Pin-bar shape limits |

## Data

Generated locally, no download and no subscription:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

This writes the SIM BTCUSDT instrument and 5,000 deterministic one-minute random-walk bars from `TestData.RandomWalkBars` (seed 7, start price 50,000, starting 2025-01-01 00:00 UTC). Period covered: 2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z.

Checksums of the generated catalog used for the submitted result:

- bars parquet SHA-256: `8d2e2f1320f93395402d33a58aa51d4eda611dfa825ec61121c12e805019f747`
- instrument JSON SHA-256: `1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a`

## Backtest configuration

`backtest.json`: SIM venue, cash account, netting, `barExecution: ohlcPath`, starting balances 1,000,000 USDT and 10 BTC, no parameter overrides. The instrument charges maker and taker fees of 0.001 (0.1%).

## Reproduce

From the repository root, with the .NET 10 SDK:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Ygz-amaya-swing-sweep-pinbar-reversal/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Ygz-amaya-swing-sweep-pinbar-reversal/backtest.json
```

The engine writes `reports/ygz-amaya-swing-sweep-pinbar-reversal/result.json`. `result.json` in this directory is that file from our run.

## Result (from the engine's result.json)

Validation: `Swing sweep pin-bar reversal: valid (0 warnings)`, both without a catalog and with `--catalog ./catalog`.

| Figure | Value |
|---|---:|
| Bars processed | 5,000 |
| Orders | 183 |
| Fills | 458 |
| Positions (closed) | 61 (61) |
| Long / short positions | 61 / 0 |
| Winners / losers | 25 / 36 |
| Win rate | 40.98% |
| Starting USDT | 1,000,000.00 |
| Ending USDT | 989,889.08684031 |
| Total P&L (USDT) | -10,110.91315969 (-1.0111%) |
| Commissions (USDT) | 12,140.3598205 |
| Max drawdown (USDT) | 10,451.56966031 (1.0448%) |
| Profit factor | 0.2392 |
| Sharpe / Sortino | -51.06 / -15.33 |
| Average winner / loser (USDT) | 127.17 / -369.17 |

Exit reasons from `positions.csv`: 37 stop, 24 target. The cooldown started 36 times (`decisions.jsonl`).

Determinism: the backtest was repeated on the same catalog. `result.json` was identical apart from run start/finish timestamps and elapsed time, and `fills.csv`, `orders.csv`, `positions.csv` and `decisions.jsonl` were byte-identical.

Honest reading: on this synthetic random walk the strategy loses 1.01%, and commissions (12,140.36 USDT) exceed the loss, so results before fees were slightly positive. The 1.5R target makes average winners smaller than average losers, and 0.1% taker fees on every fill weigh heavily on one-minute trades. It is offered as a reproducible, clearly specified reversal strategy with explicit risk rules, not as a claim of profitability.

Drafted with AI assistance; all validation and backtests were run locally with the BYTEX engine and the figures above are copied from its output.
