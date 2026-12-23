# EMA pullback reclaim

A long-only trend-pullback strategy document (schema 2.0). It is not a
parameter tweak of the shipped EMA-cross example: entry needs three
conditions at once, and the exit is a bracket-style risk rule rather than
the opposite cross.

## Idea

- **Trend filter:** the close must be above EMA(50), and EMA(50) itself must
  be rising (5-bar slope > 0).
- **Entry:** EMA(9) crosses back above EMA(21) on a bar close while both
  trend conditions hold — a pullback inside an uptrend reclaiming its short
  trend. One position at a time (`onlyWhenFlat`), market order, fixed size
  0.01 BTC (parameter `size`).
- **Exit (`risk.exit`):** stop 1.5% below the fill (parameter
  `stopPercent`), target 3% above the entry (parameter `targetPercent`),
  no trailing, and a 96-bar time stop. In the submitted run every closed
  position exited on the time stop, so read the result as "the bracket
  rarely binds at this timeframe", not as a tuned exit.

Market and timeframe follow the run configuration. The submitted backtest
uses SIM BTCUSDT, 1-minute bars.

## Data

Generated data, fully reproducible, no subscription and nothing to
redistribute: the repository's own sample generator (seeded random walk,
seed 7, start price 50,000, from `examples/Bytex.Examples/TestData.cs`).

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

That writes SIM BTCUSDT and 20,000 one-minute bars of
`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`, covering
2025-01-01 00:01 UTC to 2025-01-14 21:20 UTC. This is synthetic data: the
figures below check that the document runs and reproduces, they are not
evidence about a real market.

## Reproduce

Engine commit `1aa9c57` (Release BYTEX Engine 1.0.1), .NET SDK 10.0.405,
from the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/noctis1234-ema-pullback-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/noctis1234-ema-pullback-reclaim/backtest.json --output ./reports
```

`backtest.json` sets starting balances of 1,000,000 USDT and 10 BTC on the
SIM cash venue; fees and fills are the simulator defaults for that
instrument (taker commission visible per fill in `result.json`). No
parameter overrides and no extra seed: the only seed is the data
generator's 7.

## Result (`result.json`, run `ema-pullback-reclaim-sample`)

Figures a reviewer can check, all USDT unless stated:

- Iterations: 20,000 bars; orders 463; fills 231.
- Positions: 116 (115 closed, 1 open at the end); winners 64, losers 51;
  win rate 55.7%.
- Realized PnL 71.0138143; unrealized 1.9272; total PnL 72.9410143;
  commissions 159.8905857.
- Ending USDT balance 999,126.3337143 (below the 1,000,000 start because
  0.01 BTC is still held in the open position; BTC balance 10.01).
- Max drawdown 28.6949438 USDT; profit factor 1.508; expectancy 0.626.

Rerunning the same commands reproduced `result.json` exactly except for
run timestamps and elapsed time.

## AI use

Written and run with an AI agent (Muse) on behalf of the account owner;
every figure above is from an actual local run of the commands shown.
