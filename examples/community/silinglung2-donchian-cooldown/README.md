# Donchian breakout with EMA trend filter

Long-only document strategy: buy when the close breaks above the upper band
of a 55-bar Donchian channel (current bar excluded) while price is above a
200-bar EMA, sized at 10% of balance with a hard 10% ceiling, protected by a
stop at the Donchian lower band buffered by 0.5 ATR and a 2R target. One
position at a time (`onlyWhenFlat`), market orders, simulated venue only.

The point of the entry is a small, readable document strategy with explicit
sizing limits and an exit rule, not a profitable system. The numbers below
are the engine's own output on synthetic sample data and say nothing about
live markets.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars, simulated venue.
- Data: the engine's seeded sample catalog, written by
  `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000`
  (5,000 deterministic random-walk bars from 2025-01-01, seed 7 in
  `TestData.RandomWalkBars`, start price 50,000).
- Starting balances: 1,000,000 USDT and 10 BTC, cash account.
- Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
- No exchange account, no API keys, no deposit, no live orders.

## Reproduce

From the Bytex repository root, with this directory copied to
`examples/community/silinglung2-donchian-cooldown/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/silinglung2-donchian-cooldown/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/silinglung2-donchian-cooldown/backtest.json --output ./reports
```

Validation result on 19 December 2026: `valid (0 warnings)`.

## Result (from `result.json`, run 19 December 2026)

Period 2025-01-01T00:01Z to 2025-01-04T11:20Z, 5,000 bars:

- Orders: 21; positions: 7 (6 closed, 1 open at the end)
- Win rate on closed positions: 100% (6 winners, 0 losers) — on synthetic
  random-walk data with an upward drift, so treat this as a plumbing check,
  not an edge
- USDT: start 1,000,000.00, end 909,690.72 cash plus 11.758709 BTC held;
  total PnL +10,858.89 USDT (+1.09%), realized +10,778.69, unrealized +80.20
- Fees: 1,318.10 USDT; maximum drawdown 2,428.77 USDT (0.24%)

## AI disclosure

This entry was prepared with AI assistance, which the hackathon explicitly
allows ("AI tools are fine, as long as you ran the result yourself and it
works"). The validation and backtest above were executed by the submitter,
and every figure quoted is copied from the engine's `result.json`.

## Sensitivity check (19 December 2026)

Same strategy, same 5,000 bars, varying only the sample-catalog seed
(one-line change to the `seed` default in `TestData.RandomWalkBars`, then
`write-sample-catalog`) or the `donchianPeriod` parameter value:

| Variant | Total PnL (USDT) | Return | Max drawdown (USDT) | Positions (closed) |
|---|---|---|---|---|
| seed 7, period 55 (submitted `result.json`) | +10,858.89 | +1.09% | 2,428.77 | 7 (6) |
| seed 1, period 55 | +12,106.89 | +1.21% | 3,044.19 | 10 (9) |
| seed 42, period 55 | +14,957.30 | +1.50% | 1,276.62 | 10 (9) |
| seed 123, period 55 | +10,158.45 | +1.02% | 1,657.60 | 8 (7) |
| seed 7, period 35 | +8,940.98 | +0.89% | 2,040.95 | 10 (9) |
| seed 7, period 75 | +11,372.39 | +1.14% | 2,428.77 | 6 (5) |

Read this honestly: every variant wins and every closed position wins,
which does not show the strategy is robust — it shows the sample generator
has a built-in upward drift (`random.NextDouble() - 0.48`), so a long-only
breakout strategy is riding the data. What the table does show is that the
result is not a seed-7 fluke within this generator, and that shorter periods
trade more often for less per trade. A flat or falling market is untested by
this catalog and would be expected to hurt a long-only breakout.

## Edge cases and limits

- Flat/falling data: untested (see above); entries need a close above the
  Donchian upper band and price above the EMA, so a sustained downtrend
  should mostly keep it flat, but whipsaws around the band can still stop
  it out repeatedly.
- EMA warm-up: the 200-bar trend EMA needs roughly its first 200 bars
  before it means anything, so early breakouts in a short catalog are
  gated by an immature average.
- Open position at period end: one position was still open when the data
  ended; it is marked to market in the totals (unrealized +80.20 USDT),
  not force-closed. `largestLoser` in `result.json` comes from that open
  position's worst mark, which is why it is non-zero with zero closed losers.
- The folder name keeps "cooldown" from an early draft; the submitted
  strategy has no cooldown rule.
