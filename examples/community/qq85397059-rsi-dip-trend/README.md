# RSI dip in an uptrend

A long-only mean-reversion entry with a trend filter, as a version 2 strategy
document (`strategy.json`). It is not a copy of the shipped EMA-cross,
support-bounce or breakout-retest examples: the entry is an RSI dip that has
already turned back up, taken only while price holds above a longer trend
average.

## Idea

Short-term dips inside an uptrend are bought; dips inside a downtrend are not
"cheap", they are the trend. The strategy therefore needs three things at the
same bar close:

1. **Dip** — RSI(7) below 40, so the last few bars sold off harder than usual.
2. **Turning up** — the 3-bar slope of RSI is positive, so the dip is already
   recovering instead of still falling.
3. **Uptrend** — the close is above SMA(50), so the dip is a pullback inside a
   rising market rather than a step down in a falling one.

Market: BTC/USDT spot, one-minute bars (`bx-market:v2/SIM/BTCUSDT` in the
document; point the instrument at a live venue to run the same document in
sandbox or live).

## Risk rules

- Fixed size 0.1 BTC, long only, one position at a time (`onlyWhenFlat`, and
  the entry phase is only re-entered after the protective exit closes).
- Stop 1.5 × ATR(14) below the fill price.
- Target 2R (twice the entry-to-stop distance).
- Once the trade is 1R in profit the stop trails to breakeven.
- Time stop after 240 bars, so a dip that goes nowhere is closed rather than
  held indefinitely.

All of these are document parameters (`rsiPeriod`, `oversold`, `trendPeriod`,
`stopAtr`, `targetR`, `size`) and can be overridden from the backtest config.

## Reproduce the backtest

From the repository root, on engine commit `a0e400c`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/qq85397059-rsi-dip-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/qq85397059-rsi-dip-trend/backtest.json --output ./reports
```

The data is the engine's seeded synthetic sample catalog: 20,000 one-minute
BTC/USDT bars from 2025-01-01T00:01Z, generated deterministically by
`write-sample-catalog` (seed 7, start price 50,000), so a reviewer gets the
same bars on every machine and no data files are committed. Starting balances
are 1,000,000 USDT and 10 BTC on a simulated cash account; fills use the
simulator's bar execution with the sample instrument's 0.1% maker/taker fees.
No parameter overrides are used — the figures below are the document defaults.

`documents validate` answers `RSI dip in an uptrend: valid (0 warnings)`.

## Result

From `result.json` (the engine's JSON result for `backtest.json`), all money
figures in USDT:

| Figure | Value |
|---|---|
| Iterations | 20,000 bars |
| Orders | 144 |
| Positions | 48 closed, 0 open |
| Win rate | 43.8% (21 winners, 27 losers) |
| Ending balance | 999,689.70 (from 1,000,000.00) |
| Realized PnL | −310.30 (−0.03%) |
| Commissions | 676.92 |
| Max drawdown | 407.09 (0.04%) |
| Profit factor | 0.54 |
| Expectancy | −6.46 per position |

Honest reading: on this synthetic random walk the strategy loses money, and
commissions (676.92) are more than twice the net loss — before fees the dip
entries roughly break even, and 0.1% taker fees on 0.1 BTC clips eat the rest.
That is the expected shape for a frequent mean-reversion rule on data with no
real mean reversion in it, and it is why the run is reported as-is rather than
tuned until the sample flatters it. Anyone taking this further should test on
real venue data, widen the dip threshold or size down the fee drag, and treat
the numbers above as a reproducibility check, not a performance claim.
