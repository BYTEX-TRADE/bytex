# RSI trend pullback

A mean-reversion entry that only fires inside an uptrend, as a version 2
strategy document (`strategy.json`). No C# needed.

## Idea

Oversold readings in a downtrend usually keep falling; oversold readings
inside an uptrend are pullbacks. This strategy buys the pullback and lets
risk nodes, not a second indicator cross, decide the exit.

- **Market / timeframe:** BTCUSDT spot, 1-minute bars (document instrument
  `SIM/BTCUSDT`; retarget the instrument ref to a live venue to trade it).
- **Entry:** RSI(14) below 35 **and** close above EMA(200), only when flat.
- **Exit:** stop 2×ATR(14) below entry, target 2R, stop trailed to breakeven
  after +1R, time stop after 240 bars.
- **Risk rules:** fixed 0.1 BTC size; no new entry for 60 bars after a losing
  close (`risk.cooldown`); entries stop for the day after a 1% realised loss
  (`risk.dailyLoss`). One position at a time (`onlyWhenFlat`).

Parameters (`rsiPeriod`, `oversold`, `trendPeriod`, `size`) are document
parameters, so a sweep can vary them without editing the graph.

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/davidxshoo-collab-rsi-trend-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/davidxshoo-collab-rsi-trend-pullback/backtest.json --output ./reports
```

`documents validate` reported: `RSI trend pullback: valid (0 warnings)`.

## Result (`result.json`, run `rsi-trend-pullback`)

Reviewer-checkable figures, USDT unless stated:

- Iterations: 20,000 bars, 2025-01-01T00:01Z to 2025-01-14T21:20Z
- Orders: 210; positions: 70 (69 closed, 1 open at the end)
- Win rate: 36.2% (25 winners, 44 losers)
- Ending balance: 989,991.19642 USDT (plus 0.1 BTC open)
- Realised PnL: -579.54558; unrealised: +36.815; commissions: 993.15158
- Max drawdown: 609.521408

The strategy loses on this synthetic series, mostly to fees. That is the
honest result of the shipped parameters; the entry filter and risk rules are
the contribution, and the parameters are exposed for sweeps.

AI assistance was used to write this document; it was validated and
backtested locally and the numbers above are from that run.
