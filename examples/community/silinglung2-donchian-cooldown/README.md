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
