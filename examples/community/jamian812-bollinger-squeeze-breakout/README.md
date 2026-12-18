# Bollinger squeeze breakout with ADX confirmation

A volatility-expansion breakout. A close through the upper Bollinger band
is a common breakout trigger, but on its own it fires constantly in sideways
markets. This strategy adds two confirmations before buying: ADX must say a
trend is actually present, and the band width must already be expanding, so
the entry happens as volatility releases rather than while it is still
compressed.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` in the submitted backtest; the
  document retargets to any spot instrument by editing one `marketKey`.
- Input: 1-minute last-price bars, evaluated at the bar close.
- Long only, one position at a time (`onlyWhenFlat`).

## Entry

All of these on the same bar close:

1. Close crosses **above** the upper Bollinger band (`bbPeriod` default 20,
   `bbK` default 2 standard deviations).
2. ADX (`adxPeriod`, default 14) is above `adxMin` (default 25).
3. The slope of the band width over `widthLookback` bars (default 5) is
   positive — the bands are widening.

Entry is a market buy.

## Position sizing and risk

- Sizing mode `riskPercent` (`riskPct`, default 1% of balance), capped at
  25% of balance notional. The sizing stop estimate is
  `close - atrMult x ATR`, computed in the graph with `ind.math` nodes and
  fed to the order's `stop` input.
- Protective stop: entry price minus `atrMult` (default 2) x ATR
  (`atrPeriod`, default 14), placed by `risk.exit`.
- No fixed target. Once the trade is 1R in profit the stop trails
  `trailAtr` (default 2.5) x ATR behind the bar close and never loosens, so
  a genuine expansion run is ridden instead of capped.
- Time stop: `timeStopBars` (default 480 bars) — a breakout that has not
  followed through within eight hours of 1-minute bars is closed.

## Reproduce the backtest

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (the checkout used
for the submitted `result.json`).

Data: the Engine's synthetic sample catalog (seeded random walk, no
redistribution question), 20,000 one-minute bars:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/jamian812-bollinger-squeeze-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/jamian812-bollinger-squeeze-breakout/backtest.json --output ./reports
```

Starting balance 100,000 USDT, cash account, simulated venue with its
default fee and fill assumptions. The run writes
`reports/jamian812-bollinger-squeeze-breakout/result.json`; the submitted
`result.json` is that file, unedited.

## Reported figures (from the submitted result.json)

- Orders / fills / positions: 133 / 153 / 58 (all closed, 28 winners,
  30 losers, win rate 48.3%)
- Final account value: 99,744.43 USDT (from 100,000 USDT, -255.57 USDT,
  -0.26%; fees paid 2,899.10 USDT)
- Maximum drawdown: 919.73 USDT (0.92%)

Synthetic random-walk data proves the document runs end to end and the
figures reproduce; it says nothing about live-market profitability, and no
such claim is made.
