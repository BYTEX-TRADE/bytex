# Three-push exhaustion

A decline often ends in steps rather than at one price: a low, a lower low, a lower low again. This strategy counts those steps. It stays out of the first two, and after the third it buys the first close that beats the previous bar's high.

The count is the whole idea. There is no oscillator and no band: "late in the decline" means "three confirmed lower pivot lows since the last major pivot high", and a new major pivot high sets the count back to zero.

## Market and timeframe

`bx-market:v2/SIM/BTCUSDT`, spot, one-minute last-price bars. Long only.

## Rules

- **Push:** a minor pivot low (`level.swing`, 3 bars on each side) that is lower than the previous minor pivot low. `flow.counter` counts them.
- **Reset:** a major pivot high (`level.swing`, 12 bars on each side) starts the count again. So does finishing a trade.
- **Entry, when flat:** at least 3 pushes, and the close is above the previous bar's high, and the close is above the last minor pivot low. Market buy.
- **Exit:** stop 0.5 ATR(14) under the last minor pivot low, target 2R, or a time stop after 60 bars. The stop is placed once and does not trail.

A pivot low is only known 3 bars after it happened, so the entry is always late by at least that much. That is deliberate: an unconfirmed low is not counted.

## Position size and risk

- Risk 0.5% of the balance on the stop (`riskPercent`), and never more than 25% of the free balance in one position (`maxPercentOfBalance`), on a cash account of 10,000 USDT.
- One position at a time.
- Every position has a stop from the bar it opens on.
- The size is kept near 0.05 BTC on purpose. The simulated venue lets an order take only a share of each bar's volume, and at this size every entry and every stop fills whole, so the figures do not depend on how a partly filled stop is treated.

## How it differs from the shipped examples

`breakout-retest` buys strength above a 20-bar range, and `support-bounce` waits for price to hold above a range low. This one trades neither a range nor a level: it needs a sequence of events (three lower lows with no major high between them), built from two swing detectors of different strength and a counter.

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. From the repository root, with no existing `./catalog`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/2330913310005-source-three-push-exhaustion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/2330913310005-source-three-push-exhaustion/backtest.json --output ./reports
```

The data is generated, not downloaded: 5,000 bars, seed 7, start price 50,000 USDT, from 2025-01-01 00:01 to 2025-01-04 11:20 UTC. Fees are the sample instrument's 0.1% maker and taker. No parameter overrides, and the venue's default fill settings. Compare `reports/three-push-exhaustion/result.json` with the `result.json` here. Only `runStarted`, `runFinished` and `elapsedSeconds` should differ.

For the second column, delete `./catalog`, run the first command with `20000` in place of `5000`, and run the backtest again.

## Results

| Figure | 5,000 bars (`result.json`) | 20,000 bars |
| --- | ---: | ---: |
| Fills | 42 | 170 |
| Positions | 21, all closed | 85, all closed |
| Winners / losers | 7 / 14 | 30 / 55 |
| Final account value | 9,914.14 USDT | 9,667.67 USDT |
| Net P&L | -85.86 USDT (-0.86%) | -332.33 USDT (-3.32%) |
| Fees | 104.50 USDT | 418.78 USDT |
| Max drawdown | 87.92 USDT (0.88%) | 332.33 USDT (3.32%) |
| Profit factor | 0.37 | 0.44 |
| Average holding time | 34 minutes | 32 minutes |

## What the result means

The strategy loses on this data, and the shape of the loss is informative: fees (104.50 USDT) are larger than the whole net loss (85.86 USDT). Before costs it is close to flat, which is what a pattern should earn on a generated walk that has no exhaustion to find.

The signal parameters are the first values chosen, not the best of a search.
