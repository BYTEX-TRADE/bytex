# EMA reclaim with OBV confirmation

A long-only pullback strategy written as a version 2 strategy document. It
buys a short-term momentum reclaim only while the larger trend is up and
volume flow agrees, then manages the trade with a defined stop, a 2R target,
a breakeven trail, a trend-break exit, and a cooldown after every close.

## Trading idea

Pullbacks inside an uptrend often end with the fast average crossing back
over the mid average. That cross alone is noisy, so this strategy asks for
two confirmations before it spends anything: price must still be above the
slow trend EMA (the pullback did not break the trend), and on-balance volume
must be rising over the last bars (buyers, not just price, are returning).
Exits are mechanical: a stop under the recent range low, a target at twice
the initial risk, the stop trailed to breakeven once the trade is up 1R, an
early exit if price crosses back under the trend EMA, and a time stop. A
cooldown after every close keeps the strategy from re-entering the same
noise it just left.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the `primary` instrument
  ref to run it elsewhere).
- Input: 1-minute bars, evaluated at bar close.

## Entry conditions (all must hold on the same bar)

1. Close above the trend EMA (50).
2. Fast EMA (12) crosses above the mid EMA (26), confirmed at bar close.
3. OBV slope over the last 10 bars is positive.
4. The post-close cooldown (240 bars) has expired.

## Exit and risk rules

- Entry: market order, sized at 5% of the free quote balance
  (`percentOfBalance`), only while flat.
- Stop: the low of the last 60 completed bars minus 1 × ATR(14).
- Target: 2R (twice the distance from entry to the stop).
- Trail: stop moves to breakeven after +1R.
- Trend-break exit: close crosses below the trend EMA (50).
- Time stop: 480 bars.
- Cooldown: 240 bars after any position closes before the next entry.

All periods, the stop buffer, the size, and the cooldown are document
parameters (`fast`, `mid`, `trend`, `obvSlopeBars`, `rangeLookback`,
`atrMult`, `sizePct`, `cooldownBars`).

## Data used for the reported run

The reported figures come from the repository's own synthetic data so that
any reviewer can regenerate the exact input: the seeded random walk written
by the examples project (`TestData.RandomWalkBars`, seed 7, start price
50,000, 1-minute bars from 2025-01-01T00:00Z). Engine commit
`a0e400c3438e29dd0839bca6b081491c097606b2`. Account: cash, starting balances
1,000,000 USDT and 10 BTC, instrument fees as defined by the sample
instrument (maker 0.02%, taker 0.05%), simulated venue with book-depth
partial fills. A random walk has no exploitable structure, so no edge is
claimed: the run demonstrates the entry/exit mechanics and risk controls,
and its small loss is the expected fee drag (compare the shipped
`ema-cross` reference, which also loses on the same generator).

## Reproduce the run

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/marwankickup-ema-volume-reclaim/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/marwankickup-ema-volume-reclaim/catalog 20000
cd examples/community/marwankickup-ema-volume-reclaim
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

The engine writes `reports/marwankickup-ema-volume-reclaim/result.json`;
`result.json` in this directory is that file. Rerunning reproduces every
figure (only the run timestamps and elapsed time differ).

## Figures to check (USDT unless stated)

- Fills: 224; orders: 232
- Positions: 60 opened, 60 closed, 0 open (14 winners, 46 losers)
- Ending balance: 998,567.16 (from 1,000,000.00)
- Realized PnL: −1,432.84
- Commissions paid: 5,995.69
- Maximum drawdown: 2,644.99 (0.26%)

Period covered: 2025-01-01T00:01Z to 2025-01-14T21:20Z (20,000 one-minute
bars).
