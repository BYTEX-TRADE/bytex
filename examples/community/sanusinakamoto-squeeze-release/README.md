# Squeeze release with trend-quality gate

A long-only volatility-expansion strategy as a BYTEX version 2 strategy
document (`strategy.json`). It does nothing while volatility is ordinary. It
only becomes interested after a **squeeze** — Bollinger Bands (20, 2σ) sitting
entirely inside the Keltner Channel (EMA 20 ± 1.5 × ATR(10)) for at least five
consecutive bars, which means realised volatility (standard deviation) has
fallen below the range-based volatility (ATR) the market has been paying for.
It then buys the first close above the upper Bollinger Band, but only if the
move already has trend quality behind it: ADX(14) above 25 and +DI above −DI.
The idea is to pay for expansion only when compression came first *and*
directional movement is already established, instead of buying every band
break (most of which, on their own, are noise).

This is not a parameter change of a shipped example: the shipped documents are
an EMA cross, a range breakout with an RSI cap, and a support bounce. None of
them measures compression, uses a Bollinger/Keltner relationship, or gates on
ADX/+DI.

## Market and timeframe

- **Submitted/tested configuration:** `SIM` BTCUSDT spot
  (`bx-market:v2/SIM/BTCUSDT`), 1-minute bars, long only, one position at a
  time. This matches the deterministic sample catalog, so anyone can reproduce
  the run with no venue account and no downloaded data.
- **Intended research use:** the same document retargeted to a liquid spot
  pair on 15-minute to 1-hour bars (change `step` in
  `candleSeriesDefinitions` and the market key). On 1-minute bars the stop
  distance is a fraction of a percent, so fees dominate — see the honest
  result below. No live-trading claim is made.

## Entry rules (all must hold on the same bar close)

1. **Squeeze held:** `bb.upper < kc.upper` and `bb.lower > kc.lower` for at
   least `squeezeBars` = 5 consecutive bars (`cond.holdFor`).
2. **Release:** close crosses above `bb.upper` on a bar close
   (`cond.cross`, `confirm: barClose` — intra-bar spikes do not count).
3. **Trend quality:** ADX(14) > `adxMin` = 25.
4. **Direction:** +DI > −DI.
5. **Cooldown clear:** no losing position closed in the previous 60 bars
   (`risk.cooldown`).

Entry is a market buy, `onlyWhenFlat: true`. Phases mirror the shipped
examples: entry conditions live in the `entry` phase, the order and risk
nodes are always active, `buy:filled` moves to `manage`, and
`protect:closed` returns to `entry`.

## Position sizing and risk rules

- Sizing mode `riskPercent`, `riskPct` = 0.5% of balance at risk to the stop
  price, **capped at `maxPercentOfBalance` = 10%** notional. On 1-minute bars
  the stop distance is so small that the 10% cap is the binding constraint —
  that is deliberate: it bounds fee drag and exposure when the risk-based
  size would otherwise be enormous. The wired `buy:stop` price is the actual
  stop level (Bollinger middle − `stopAtr` × ATR(14), computed with two
  `ind.math` nodes), not an approximation.
- **Stop:** Bollinger middle − 1.0 × ATR(14) (`risk.exit`, anchor `level`,
  ATR offset).
- **Target:** 2R (twice the entry-to-stop distance).
- **Trail:** stop moves to breakeven after +1R, never loosens.
- **Time stop:** 240 bars. A squeeze release that has not worked in four
  hours of 1-minute bars is treated as failed, not held and hoped over.
- **Cooldown:** 60 bars with no new entry after a losing close, so a choppy
  release cannot machine-gun entries.
- Long only, spot, no leverage, no averaging down, one position at a time.

## Parameters

| Parameter | Default | Meaning |
| --- | ---: | --- |
| `bandPeriod` | 20 | Bollinger and Keltner period (bars) |
| `bbK` | 2 | Bollinger width (σ) |
| `kcK` | 1.5 | Keltner width (× ATR(10)) |
| `squeezeBars` | 5 | Minimum consecutive squeeze bars |
| `adxMin` | 25 | Minimum ADX(14) |
| `stopAtr` | 1 | Stop distance below Bollinger middle (× ATR(14)) |
| `riskPct` | 0.5 | Risk per trade, % of balance (ceiling; 10% notional cap also applies) |

Defaults are the textbook squeeze settings (20/2σ inside 20/1.5 ATR, five-bar
minimum, ADX 25 as "strong trend"), chosen before looking at results, not
fitted to the sample.

## Reproduce it

From the repository root (Engine 1.0.1, `main` as of 2026-12-30):

```sh
# 1. deterministic sample catalog: 20,000 seeded 1-minute SIM BTCUSDT bars
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. validate the document (add --catalog ./catalog for instrument/coverage checks)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/sanusinakamoto-squeeze-release/strategy.json \
  --catalog ./catalog

# 3. backtest: 100,000 USDT cash account, no parameter overrides
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sanusinakamoto-squeeze-release/backtest.json \
  --output ./reports
```

`backtest.json` sets `payload.documentPath` to the submitted document, venue
`SIM`, cash account, starting balance `100000 USDT`, `barExecution: ohlcPath`,
data `./catalog` bars
`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`, output `./reports`. The
engine writes `reports/<run-id>/result.json`.

The data is generated, not downloaded: `write-sample-catalog` writes
`TestData.RandomWalkBars` (seed 7, start price 50,000, from
2025-01-01T00:00Z). There is nothing to redistribute and no subscription
needed; the generator command, seed and bar count above are the dataset
identity.

## Reported result — and what it is not

`result.json` in this directory **is** engine output, produced by the exact
commands above on 2026-12-30 (`documents validate`: valid, 0 warnings).
`simulate.py`, a small dependency-free Python re-implementation of the same
rules, is included as an independent check (note: its `--write` flag
overwrites `result.json`/`trades.csv` with simulator output, so run it in a
copy if you want to keep the engine file).

Engine result, 20,000 bars, 100,000 USDT start: 189 orders, 63 closed
positions (23 winners, win rate 36.5%), final equity 99,261.16 USDT
(−0.74%), fees 1,255.44 USDT, max drawdown 892.77 USDT (0.89%), profit
factor 0.59, flat at end. The independent simulator on the same seeded
series agrees in sign and scale:

| Figure | Value |
| --- | ---: |
| Closed trades | 54 (20 winners, win rate 37.04%) |
| Final equity | 99,403.59 (−0.596%) |
| Total fees | 1,076.83 |
| Max drawdown | 596.41 (0.596% of start) |
| Profit factor | 0.609 |
| Average win / average loss | +46.55 / −44.92 |
| Bars in position | 2,045 of 20,000 (10.2%) |
| Open at end | flat |
| Buy-and-hold, same window, no fees | 189,358.12 |

Read that honestly: **on this synthetic series the strategy loses a little,
and fees are larger than the loss.** That is the expected outcome — a seeded
random walk contains no squeeze-release edge by construction, and its upward
drift (50,000 → 94,660.73) rewards simply holding, which a flat-most-of-the-
time strategy cannot match. The run is evidence that the document trades as
specified, sizes within its caps, exits on stop/target/time, cools down after
losses, and keeps drawdown at the scale the risk rules imply — not evidence
of alpha. Anyone evaluating this for real markets should run it on archived
venue data at 15-minute/1-hour bars, where the stop distance is large
relative to fees, before believing anything.

Parameter neighbourhood (one at a time, same simulator; full table in
`result.json`): ADX 20/25/30 → −1.483% / −0.596% / −0.549%; squeeze bars
3/5/8 → −0.578% / −0.596% / −0.492%; stop 0.5/1.0/1.5 ATR → −0.899% /
−0.596% / −0.023%. No neighbourhood turns the synthetic result positive,
which is consistent with "no edge in this data" rather than a knife-edge
parameter choice. The defaults were not moved to the best cell.

## Files

| File | Contents |
| --- | --- |
| `strategy.json` | Version 2 strategy document (19 nodes, 31 edges) |
| `backtest.json` | Runnable engine backtest configuration (above) |
| `result.json` | Engine backtest result (commands above) |
| `simulate.py` | Independent simulator cross-check (stdlib only) |
| `trades.csv` | The 54 closed trades from that run |
| `README.md` | This file |

## Disclosure

Drafted with AI assistance. The document was checked node-by-node against
`docs/concepts/documents.md`, the shipped example documents and the node
catalog source (types, ports and parameter names), and the numbers above are
real output on the stated data. The author ran the engine validate/backtest
commands above on 2026-12-30 (validate: 0 warnings; figures in the result
section), and the BYTEX team re-runs every community strategy itself.
