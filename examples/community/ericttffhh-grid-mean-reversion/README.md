# Grid mean reversion — neutral grid over HYPE-USDT-SWAP

Community strategy entry for the Bytex Open-Source Trading Engine
Hackathon. The idea comes from running small neutral grids live:
price oscillates inside a range far more often than it trends, so
resting buy legs below price and short legs above price harvest the
oscillation one grid spacing at a time, while a total-return stop
(±16%) caps the damage when price leaves the range for good.

## Strategy

- Market: OKX `HYPE-USDT-SWAP`, 1-hour candles (public data, no keys)
- Range: start price ±12%, 20 geometric grids (≈1.2% spacing)
- Sizing: 1,000 USDT capital, 3x leverage, equal notional per grid
- Entry: a leg opens when price crosses its resting grid line
- Exit: the leg closes one grid line away (longs sell one line up,
  shorts buy one line down); whole strategy stops at ±16% total return
- Fees: 0.05% taker per fill

`strategy.json` expresses the mean-reversion core as a Bytex v2
strategy document (EMA(48) pullback entry). The full grid simulation
lives in the companion GridForge engine (original Python, paper only),
which produced `result.json`.

## Evidence (GridForge run, real OKX public candles)

400 hourly candles, 2026-11-30 → 2026-12-17, start 65.136 → end 66.169:

- Fills 232, closed legs 114
- Realised PnL +206.15 USDT, fees 17.40 USDT
- Final equity 1,160.93 USDT (**+16.09%**, take-profit stop hit)
- Max drawdown 8.81%

Reproduce:

```sh
python3 backtest.py --inst HYPE-USDT-SWAP --bar 1H --days 14 \
    --grids 20 --capital 1000 --leverage 3 --out result-hype-14d.json
```

Figures will differ slightly as new candles arrive; the committed
`result.json` is the exact run reported above.

## Honest limitations

Legs only close at their grid target, so leg win rate is 100% by
construction; risk appears as open-leg unrealised PnL and drawdown.
No slippage, partial fills, or funding payments are modelled.
Grids lose in one-way trends — that is what the ±16% stop is for.
Past simulation is not a promise of profit.

## Bytex engine validation (to run before PR)

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ericttffhh-grid-mean-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ericttffhh-grid-mean-reversion/backtest.json \
  --output ./reports
```

AI disclosure: AI tools were used; every figure above was produced by
running the code, not estimated.
