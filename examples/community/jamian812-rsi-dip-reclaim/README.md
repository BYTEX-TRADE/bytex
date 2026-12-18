# RSI dip reclaim with trend filter

A mean-reversion entry that only fires inside an uptrend. Dips in a rising
market tend to be bought; dips in a falling market tend to continue. This
strategy separates the two with a slow EMA and uses RSI to time the reclaim
rather than trying to catch the exact bottom.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` in the submitted backtest; the
  document retargets to any spot instrument by editing one `marketKey`.
- Input: 1-minute last-price bars, evaluated at the bar close.
- Long only, one position at a time (`onlyWhenFlat`).

## Entry

All of these on the same bar close:

1. Close is above the trend EMA (`trendPeriod`, default 200).
2. RSI (`rsiPeriod`, default 14) crosses back **above** the oversold line
   (`oversold`, default 30) — the dip is being reclaimed, not merely touched.

Entry is a market buy.

## Position sizing and risk

- Sizing mode `riskPercent` (`riskPct`, default 1% of balance), capped at
  25% of balance notional so a tight stop cannot turn "risk 1%" into the
  whole account. The sizing stop estimate is `close - atrMult x ATR`,
  computed in the graph with `ind.math` nodes and fed to the order's `stop`
  input.
- Protective stop: entry price minus `atrMult` (default 1.5) x ATR
  (`atrPeriod`, default 14), placed by `risk.exit`.
- Target: `targetR` (default 2) times the entry-to-stop distance.
- Trail: once the trade is 1R in profit the stop moves to breakeven and
  never loosens.
- Time stop: `timeStopBars` (default 240 bars) — a dip that has not worked
  within four hours of 1-minute bars is closed rather than held on hope.

## Reproduce the backtest

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (the checkout used
for the submitted `result.json`).

Data: the Engine's synthetic sample catalog (seeded random walk, no
redistribution question), 20,000 one-minute bars:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/jamian812-rsi-dip-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/jamian812-rsi-dip-reclaim/backtest.json --output ./reports
```

Starting balance 100,000 USDT, cash account, simulated venue with its
default fee and fill assumptions. The run writes
`reports/jamian812-rsi-dip-reclaim/result.json`; the submitted `result.json`
is that file, unedited.

## Reported figures (from the submitted result.json)

- Orders / fills / positions: 72 / 60 / 24 (all closed, 9 winners, 15 losers,
  win rate 37.5%)
- Final account value: 99,180.85 USDT (from 100,000 USDT, -819.15 USDT,
  -0.82%; fees paid 1,195.41 USDT)
- Maximum drawdown: 902.56 USDT (0.90%)

Synthetic random-walk data proves the document runs end to end and the
figures reproduce; it says nothing about live-market profitability, and no
such claim is made.
