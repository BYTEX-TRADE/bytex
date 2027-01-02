# Midpoint reclaim

Long-only JSON strategy document for the Bytex engine (schema 2.0).

## Idea

A range has a middle. When price has been living in the lower half of its
16-hour range and then closes back above the midpoint, buyers have reclaimed
the range — but if RSI is already stretched, that reclaim is a chase, not an
entry. This strategy buys only the un-stretched reclaim: close crosses above
the midpoint of the previous 960 one-minute bars while RSI(14) is still
below 55.

It is deliberately not a breakout (nothing here buys a new high) and not a
support bounce (nothing here buys near the low). The trigger is the midpoint
itself, and losing the midpoint again is the invalidation.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget by editing the one
  `marketKey`; the document names the instrument once, under `primary`)
- Candles: 1-minute, `last` price, provider source
- Lookback: 960 bars (16 hours) for the range midpoint

## Entry and exit

- **Entry:** `cond.cross` — close crosses above `level.range` midpoint
  (`excludeCurrent: true`, bar-close confirmation) **and** RSI(14) < 55
  (`cond.compare`), combined with `cond.all`. Market order, only when flat.
- **Stop:** 2 × ATR(14) below the midpoint (`risk.exit`, level anchor).
- **Target:** 1.2R.
- **Trail:** stop moves to breakeven after +1R.
- **Sizing:** `riskPercent` 0.5% of balance per stop-out, capped at
  `maxPercentOfBalance` 5% of the free quote balance. The cap matters: with a
  stop only ~2 ATR away, uncapped risk sizing makes positions so large that
  0.1% taker fees dominate every other number in the result (measured in the
  reference run below: at a 25% cap, fees were ~5× the capped run).
- One position at a time (`onlyWhenFlat`, entry/manage phases).

Parameters (`lookback`, `rsiCap`, `atrMult`, `riskPct`) are document
parameters, so a sweep can vary them without editing nodes.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/aestiora-agent-midpoint-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/aestiora-agent-midpoint-reclaim/backtest.json \
  --output ./reports
```

`backtest.json` runs the document on the SIM venue, 100,000 USDT starting
balance, no parameter overrides (document defaults above).

## Engine result

Run for real on 2027-01-02 against Engine commit `3019939`
(Engine 1.0.3), .NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64.
`documents validate` reported: `Midpoint reclaim: valid (0 warnings)`.
Catalog generated with `write-sample-catalog ./catalog 20000`
(SIM BTCUSDT, 20,000 one-minute bars, 2025-01-01 to 2025-01-14).
Full engine output is in `result.json`; checkable figures:

| Figure | Value |
| --- | --- |
| Starting balance | 100,000 USDT |
| Ending balance | 99,960.15 USDT |
| Net PnL | −39.85 USDT (−0.04%) |
| Orders / positions | 21 / 7 closed, 0 open |
| Win rate | 57.1% (4 winners, 3 losers) |
| Total commissions | 70.03 USDT |
| Max drawdown | 95.55 USDT (0.10%) |
| Profit factor | 0.56 |

Honest read: slightly negative on the sample catalog, commissions
(70.03) exceed the net loss. No profit claim.

## Reference result (not an engine result)

`reference_backtest.py` is an independent Python implementation of exactly
these rules, included so the logic can be checked without the engine. It is
**not** the Bytex engine and its figures are **not** engine figures; the
engine `result.json` must come from the `backtest` command above.

Deterministic synthetic data: 20,000 one-minute bars, seed 42,
regime-switching random walk, start price 50,000. Fees 0.10% taker both
sides, entries at bar close, stop checked before target within a bar.

| Figure | Value |
| --- | --- |
| Starting balance | 100,000 USDT |
| Ending balance | 99,737.04 USDT |
| Net PnL | −262.96 USDT (−0.26%) |
| Trades | 31 (15 wins, 48.4% win rate) |
| Total fees | 309.61 USDT |
| Max drawdown | 285.55 USDT |
| Buy-and-hold (same synthetic series) | +15.15% |

Honest read: on this synthetic series the strategy loses slightly, and fees
(309.61) exceed the net loss — gross of fees it is roughly flat. That is the
expected shape for a midpoint-reclaim rule on a random walk with no real
range structure; the submission is the reproducible document, its risk
rules, and the fee-cap sizing decision, not a profit claim. Parameters are
conventional round numbers (960 bars, RSI 55, 2 ATR, 1.2R, 0.5% risk), not
the output of a grid search.

Run it with `python3 reference_backtest.py`; it rewrites
`reference-result.json` with the full trade list.

## AI disclosure

This strategy document, README and reference implementation were written with
AI assistance. Validation, the engine backtest and the reference backtest
were run for real; every figure above is actual output on 2027-01-02.
