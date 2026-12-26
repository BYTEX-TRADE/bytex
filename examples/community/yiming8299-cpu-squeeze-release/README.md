# Squeeze release with trend gate

A long-only community strategy for the [Bytex](https://github.com/BYTEX-TRADE/bytex)
open-source trading engine, submitted as a version 2 strategy document
(`strategy.json`) with a runnable backtest configuration (`backtest.json`),
plus a zero-dependency Node reference implementation of the same rules so the
logic can be run, tested and cross-checked without the engine.

## Idea

Volatility contracts before it expands. When Bollinger Bands (20, 2) sit
fully inside the Keltner Channel (20, 1.5 × ATR10) the market is in a
"squeeze": realised deviation is smaller than the ATR-based channel allows.
This strategy waits for that contraction to hold, then buys the release —
but only when the release agrees with the prevailing trend, because a
squeeze can also release downwards into a falling market.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (the engine's simulated venue), 1-minute bars,
  as in the shipped document examples, so the sample catalog reproduces it.
- Long only, one position at a time (`onlyWhenFlat`).
- The same document retargets to a live venue by editing the instrument
  `marketKey` and candle series; nothing else is venue-specific.

## Rules

Entry, all on the bar close:

1. **Squeeze held** — Bollinger upper < Keltner upper *and* Bollinger lower >
   Keltner lower for at least 3 consecutive bars (`cond.compare` ×2 →
   `cond.all` → `cond.holdFor`). A `flow.latch` arms on that event, so a
   release a few bars after the squeeze ends still counts. The latch lives
   in the entry phase with `resetOnPhaseEntry`, so it clears when the
   strategy returns to the entry phase after a position closes — one
   squeeze cannot fire twice. (An explicit `buy:filled → latch:reset`
   feedback edge was removed because the document validator rejects graph
   cycles; the phase reset is the engine's intended pattern.)
2. **Release** — the close crosses above the upper Bollinger band
   (`cond.cross`, bar-close confirmation).
3. **Trend gate** — ADX(14) +DI > −DI and the close is above EMA(50).
4. **Cooldown** — no entry for 30 bars after a losing position closes
   (`risk.cooldown`, wired through a `flow.gate`).

Risk (`risk.exit` + `act.order` sizing):

- Stop: lower Bollinger band minus 0.5 × ATR(14), anchored at entry time.
- Target: 2R. Stop trails to breakeven after +1R. 240-bar time stop.
- Sizing: risk 1% of balance to the stop, notional capped at 25% of balance
  (`riskPercent` with `maxPercentOfBalance`). On 1-minute bars the stop is
  tight, so the notional cap is usually the binding constraint — stated
  plainly rather than hidden.

Parameters exposed in the document: `squeezeBars` (3), `kcK` (1.5),
`stopAtrOffset` (0.5), `riskPct` (1), `cooldownBars` (30).

## Run it in the engine

From the root of a `BYTEX-TRADE/bytex` checkout with the .NET 10 SDK:

```sh
# synthetic SIM catalog, 20,000 one-minute bars (deterministic)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# validate the document (structure, then against the catalog)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/yiming8299-cpu-squeeze-release/strategy.json --catalog ./catalog

# backtest (documentPath in backtest.json is relative to the repo root)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/yiming8299-cpu-squeeze-release/backtest.json --output ./reports
```

The engine writes `reports/squeeze-release-trend-gate/result.json`; the
copy from the run below is committed here as `result.json`. Starting
balance 100,000 USDT, SIM venue, no parameter overrides. The sample
catalog is the engine's own deterministic random walk (seed 7, start
50,000, 20,000 one-minute bars from 2025-01-01), so anyone can regenerate
the exact input with the first command.

**Validated and run locally** against engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8` (.NET SDK 10.0.405):
`documents validate --catalog ./catalog` reports **valid (0 warnings)**,
and rerunning the backtest reproduces every figure below exactly
(orders, positions, PnL, fees, drawdown).

## Run the reference implementation

Node 18+, no dependencies:

```sh
node src/cli.mjs            # seeded dataset -> report, result.json, data.csv
node --test "test/*.test.mjs"
node src/server.mjs         # demo UI at http://localhost:4173
node tools/sensitivity.mjs  # parameter neighbours + random-walk control
python3 tools/verify.py     # independent re-implementation cross-check
```

The reference implementation mirrors the engine's indicator conventions:
EMA seeds with the first input, ATR is Wilder-smoothed, Bollinger Bands and
the Keltner Channel read the typical price (H+L+C)/3 with population
deviation, ADX is Wilder's with the first value on bar 2N−1. Signals fill
at the next bar's open; stop/target are checked against each bar's range
with the stop assumed first when both are touched; fees are 0.1% per side;
slippage is zero. Those fill assumptions are the reference model's, and the
engine's simulated venue will produce different fills and fees.

## Results (engine, sample catalog)

Engine backtest on the sample catalog described above — a plain random
walk with no regime structure, 0.1% maker/taker fees, simulated partial
fills. `result.json` is the engine's full output.

| Figure | Value |
|---|---|
| Period / bars | 2025-01-01 00:01 UTC → 2025-01-14 21:20 UTC, 20,000 bars |
| Positions | 171 (170 closed, 1 open at end; 70 winners, 100 losers, win rate 41.2%) |
| Fills / orders | 441 fills, 515 orders |
| Total PnL | −923.68 USDT (−0.92% on 100,000 USDT start) |
| Realized / unrealized | −989.71 / +66.03 USDT |
| Ending balances | 74,244.35 USDT cash + 0.262326 BTC (open position) |
| Fees paid | 8,408.51 USDT |
| Profit factor | 0.92 |
| Max drawdown | 3,299.50 USDT (3.29%) |
| Sharpe / Sortino | −1.70 / −2.10 |

**Read this before the table:** this is the honest number. The sample
catalog is a random walk, so there is no contraction-then-expansion
structure to harvest; gross trading gains are real but smaller than the
8,408.51 USDT of fees from 171 round trips on 1-minute bars. That matches
the random-walk control in the reference implementation below (−6.0% to
−7.3% there, where the walk is harsher). The submission is the
reproducible document and its risk rules, not a profit claim: on data
without regime structure, these rules lose a little after fees, and the
drawdown stays bounded (3.29%) because sizing and stops do their job.

## Results (reference implementation, seeded synthetic data)

The dataset is generated by `src/data.mjs` (seed 20261226, 20,000 bars; `node src/cli.mjs` writes it to `data.csv`, not committed here): a
regime-switching walk that alternates quiet contraction with trending
expansion and sell-offs. `reference-result.json` is the full output. This
is a different dataset and a simpler fill model than the engine run
above, so the two results are not directly comparable — the engine
number is the one a reviewer reproduces from `backtest.json`.

| Figure | Value |
|---|---|
| Starting / final equity | 100,000 → 120,349.88 USDT (+20.35%) |
| Trades | 151 (71 wins, 80 losses, win rate 47.0%) |
| Profit factor | 2.73 |
| Max drawdown | 1,429.56 USDT (1.43%) |
| Fees paid | 8,414.84 USDT |
| Squeeze bars | 3,943 / 20,000 (19.7%) |
| Exits | target 63, stop 55, breakeven-stop 20, time-stop 12, end-of-data 1 |

**Read this before the table:** the generator alternates contraction with
expansion by construction, which flatters any squeeze/breakout rule. The
headline number demonstrates that the document's logic trades, respects its
risk rules and reproduces exactly — it is not evidence of a live edge. Two
checks keep that honest (`node tools/sensitivity.mjs`):

- One-parameter neighbours (Keltner width, squeeze length, target R, stop
  offset, trend period, cooldown) all stay in the same region on this data,
  so the result is not a knife-edge parameter fit.
- **Control:** on a plain random walk with matched volatility and no regime
  structure, the same rules *lose* 6.0–7.3% after fees across three seeds.
  Without contraction-then-expansion structure there is nothing to harvest,
  and fees dominate. Anyone running this on real data should expect the
  control, not the headline, until proven otherwise.

`tools/verify.py` re-implements the rules independently (batch formulas
over `data.csv`, no shared code) and reproduces the trade count, final
equity and first/last trades exactly.

## Files

| File | Purpose |
|---|---|
| `strategy.json` | Engine v2 strategy document (19 nodes, 31 edges) |
| `backtest.json` | Engine backtest configuration (SIM, 100,000 USDT) |
| `result.json` | Engine result from the run above (sample catalog, commit `0cc833d`) |
| `reference-result.json` | Reference-implementation result on its seeded regime dataset (different data and fill model; see below) |
| `src/` | Indicators, strategy state machine, backtester, CLI, demo server |
| `test/` | 23 Node tests: indicator values, risk invariants, document structure |
| `tools/` | Sensitivity/control runs, independent Python cross-check |

AI assistance was used to draft the document, reference implementation and
tests; every reported number was produced by running the code above.
