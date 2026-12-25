# Donchian breakout with ADX filter

A trend-breakout entry gated by trend strength, as a version 2 strategy
document (`strategy.json`). No C# needed.

## Idea

Most channel breakouts in a ranging market are false. This strategy only
takes the breakout when ADX says a trend is already measurable, and lets
risk nodes manage the exit.

- **Market / timeframe:** BTCUSDT spot, 1-minute bars (document instrument
  `SIM/BTCUSDT`; retarget the instrument ref to a live venue to trade it).
- **Entry:** close above the Donchian(55) upper band of the prior bars
  (`excludeCurrent: true`, so the current bar can break the channel) **and**
  ADX(14) above 25, only when flat.
- **Exit:** stop 2×ATR(14) below entry, target 2.5R, stop trailed 2×ATR
  behind the close after +1R, time stop after 480 bars.
- **Risk rules:** fixed 0.1 BTC size; no new entry for 120 bars after a
  losing close (`risk.cooldown`); entries stop for the day after a 1%
  realised loss (`risk.dailyLoss`). One position at a time (`onlyWhenFlat`).

Parameters (`channelPeriod`, `adxLine`, `size`) are document parameters, so
a sweep can vary them without editing the graph.

## Reproduce the backtest

Engine commit: `0cc833d` (main, 25 Dec 2026). Data is the repository's own
deterministic synthetic catalog: `write-sample-catalog` writes 20,000
one-minute random-walk bars, seed 7, start price 50,000, from 2025-01-01.
Starting balances 1,000,000 USDT + 10 BTC; instrument fees are the sample
instrument's 0.1% maker/taker. This is synthetic data: the figures prove the
document runs and trades as described, not that the idea is profitable.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/davidxshoo-collab-donchian-adx-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/davidxshoo-collab-donchian-adx-breakout/backtest.json --output ./reports
```

`documents validate` reported: `Donchian breakout with ADX filter: valid (0 warnings)`.

## Result (`result.json`, run `donchian-adx-breakout`)

Reviewer-checkable figures, USDT unless stated:

- Iterations: 20,000 bars, 2025-01-01T00:01Z to 2025-01-14T21:20Z
- Orders: 255; positions: 85 (all closed)
- Win rate: 32.9% (28 winners, 57 losers)
- Ending balance: 999,179.96018781 USDT
- Realised PnL: -820.03981219; commissions: 1,187.2252086
- Max drawdown: 851.01862919

The strategy loses on this synthetic series, mostly to fees. That is the
honest result of the shipped parameters; the ADX gate and risk rules are
the contribution, and the parameters are exposed for sweeps.

AI assistance was used to write this document; it was validated and
backtested locally and the numbers above are from that run.
