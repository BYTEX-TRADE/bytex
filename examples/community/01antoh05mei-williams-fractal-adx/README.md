# Williams fractal break with ADX gate

A long-only trend entry built on confirmed swing points instead of a rolling
range. A Williams fractal high is a bar whose high is higher than the two
bars on each side of it; it is only known two bars later, which is exactly
the lag this strategy accepts in exchange for a level the market actually
printed and then left alone.

## Idea

Rolling-range breakouts fire on the highest high of a window, a level that
moves every bar and that the current bar itself can set. A fractal high is
different: once confirmed, it stays fixed until a newer fractal replaces
it, so a close through it means price accepted above a defended swing, not
just above a window edge. The weakness of fractal breaks is chop: in a
sideways market every small swing gets crossed. The ADX gate is there to
refuse those entries. ADX above 20 says a trend exists, and +DI above -DI
says buyers, not sellers, are the ones moving it. The fractal low on the
other side of the swing gives a structural stop instead of an arbitrary
distance.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated BTC/USDT spot).
- Input: one-minute bars, last price, provider source
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- Evaluation at bar close only. No tick evaluation, no short side.

## Entry and exit

Entry, all on the same bar close, only while flat:

1. Close crosses above the last confirmed fractal high
   (`level.swing`, strength 2, the classic five-bar fractal).
2. ADX(14) is above 20.
3. +DI is above -DI.
4. No losing position closed in the last 60 bars (cooldown).

Exit, managed by `risk.exit` from the fill:

- Stop anchored at the last fractal low, offset a further 0.5 ATR(14)
  below it, so a wick into the swing low does not end the trade.
- Target at 2R, twice the entry-to-stop distance.
- After 1R of profit the stop trails to breakeven and never loosens.
- Time stop after 480 bars (eight hours of one-minute bars) closes a
  position that went nowhere.

## Position sizing and risk rules

- `riskPercent` sizing: a stop-out may cost 0.5% of the balance. The stop
  distance is entry minus fractal low, so a wide swing buys a smaller
  position automatically.
- A ceiling caps the estimated position value at 25% of the free balance.
  This matters because a fractal low very close to the entry would
  otherwise let risk-percent sizing stake most of the account.
- One position at a time (`onlyWhenFlat`, plus the entry and manage
  phases). No averaging down, no adding to a loser.
- 60-bar cooldown after a losing close, so a failed break in chop does
  not immediately re-enter on the next swing.

Parameters are document parameters (`strength`, `adxPeriod`, `adxFloor`,
`atrMult`, `riskPct`, `maxBalancePct`) and can be swept without editing
nodes. The submitted run uses the defaults above.

## Data

Generated data, fully reproducible from this repository. The sample
catalog writer in `examples/Bytex.Examples` produces deterministic
random-walk one-minute bars: seed 7, start price 50,000, starting
2025-01-01T00:00:00Z, drift `(NextDouble() - 0.48) * price * 0.002` per
bar. This run used 20,000 bars, 2025-01-01T00:01Z to
2025-01-14T21:20Z. Engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.116.

Read the result with the generator in mind: the drift term is positive on
average, price roughly doubles across the sample, and a long-only strategy
is being graded on a rising tape. The figures below prove the document
runs, sizes, stops and targets as described. They are not evidence of an
edge on real BTC data, and the fee line is the honest warning: 112
positions in 20,000 one-minute bars paid 56,301 USDT of commissions on a
1,000,000 USDT account. Turnover, not signal quality, dominates at this
timeframe.

## Reproduce

From the repository root:

```sh
dotnet build
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/01antoh05mei-williams-fractal-adx/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/01antoh05mei-williams-fractal-adx/backtest.json --output ./reports
```

Validation reported: `Williams fractal break with ADX gate: valid
(0 warnings)`. The backtest writes
`reports/01antoh05mei-williams-fractal-adx/result.json`; the copy in this
directory is that file from the run reported below. Rerunning the same
commands reproduces the same orders and figures, apart from run
timestamps and elapsed time. The catalog and reports directories are
generated output and are not part of this submission.

## Backtest result

Configuration: `backtest.json` in this directory. Starting balances
1,000,000 USDT and 10 BTC on the SIM cash venue, instrument fees 0.1%
maker and taker from the sample instrument, no parameter overrides.

Figures a reviewer can check in `result.json` (USDT unless stated):

| Figure | Value |
| --- | ---: |
| Bars processed | 20,000 |
| Orders | 337 |
| Positions closed / open | 112 / 0 |
| Winners / losers | 53 / 59 |
| Win rate | 47.3% |
| Ending balance | 1,016,263.74 |
| Net PnL | +16,263.74 (+1.63%) |
| Commissions paid | 56,301.06 |
| Max drawdown | 11,927.50 (1.19%) |
| Profit factor | 1.27 |
| Expectancy per position | +145.21 |
| Largest winner / loser | +3,258.20 / -2,619.40 |
| Average position duration | 1h 22m |

The BTC balance ends where it started (10 BTC); every position closed.
The largest loser is about 0.26% of the starting balance, inside the 0.5%
risk budget, which is the sizing rule doing its job when the stop is hit
with fees and slippage included.

## What would change my mind

Three checks before trusting this anywhere near live data: run it on real
archived BTC bars at a slower timeframe (the fractal lag costs less and
fees cost far less), sweep `adxFloor` and `strength` to see whether the
gate earns its keep against the same entries without it, and compare
against the rolling-range breakout example on identical data to measure
what the confirmed-swing level actually adds.
