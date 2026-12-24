# Trend-dip rider

A JSON strategy document (Engine document format v2) that buys pullbacks
inside an established uptrend, and stays out otherwise.

## Idea

Most dip-buying rules fire in downtrends too. This one requires three
independent confirmations before it spends anything:

1. **Trend direction** — fast EMA (21) above slow EMA (55) on 1-minute bars.
2. **Trend strength** — ADX(14) above 28, so the EMA alignment is a real
   trend and not two lines braiding sideways.
3. **Dip recovery trigger** — RSI(14) crossing back up through 45. The
   entry is the recovery, not the dip itself, so the strategy does not
   catch a falling knife bar by bar.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` in the submitted backtest
  (retarget by editing the one `marketKey` in `strategy.json`).
- Input: 1-minute candles, evaluated on bar close.

## Entry and exit

- Entry: market buy when all three conditions above hold on a bar close,
  only when flat, and only after the cooldown (below) has expired.
- Stop: 1.5 × ATR(14) below the fill price.
- Target: 2R (twice the entry-to-stop distance).
- Trail: stop moves to breakeven after +1R.
- Time stop: 480 bars.
- Cooldown: 240 bars after any close, so one trend leg is not re-bought
  repeatedly at rising prices.

## Position sizing and risk rules

- Risk-based sizing: a stop-out costs 0.1% of the free USDT balance
  (`riskPercent`), with a hard ceiling of 2% of balance per order
  (`maxPercentOfBalance`). The ceiling matters: with a near stop,
  risk-percent sizing alone would stake far more than intended.
- One position at a time (`onlyWhenFlat` plus the entry/manage phases).

## Reproduce the backtest

Engine commit: `0cc833d` (main, 2026-12-24). .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64.

Data is the repository's own seeded synthetic catalog, so anyone can
regenerate the exact bars:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 30000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tcj3187-star-trend-dip-rider/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tcj3187-star-trend-dip-rider/backtest.json \
  --output ./reports
```

`documents validate` result: **valid, 0 warnings** (with and without
`--catalog`).

## Reported result (`result.json`, USDT)

30000 one-minute bars, 2025-01-01T00:01Z → 2025-01-21T20:00Z,
starting balance 1,000,000 USDT + 10 BTC, simulated venue fees/fills
as configured by the engine defaults in `backtest.json`.

| Figure | Value |
| --- | --- |
| Orders | 93 |
| Positions (closed / open) | 31 / 0 |
| Win rate | 38.7 % (12 winners, 19 losers) |
| Ending USDT balance | 999,330.63 |
| PnL | -669.37 USDT (-0.07 %) |
| Fees paid | 1,240.44 USDT |
| Max drawdown | 780.45 USDT (0.08 %) |
| Sharpe | -6.40 |

Honest read: on this seeded random-walk sample the strategy roughly
breaks even before fees and loses the fees — the same pattern the
shipped EMA-cross example shows (-0.30 % on its 5,000-bar window).
The entry filters cut trade count and drawdown hard versus an
unfiltered dip rule (an earlier variant without the ADX/cooldown
gates took 112 positions and lost -1.58 % on the same bars), but
nobody should read a synthetic-sample result as evidence of an edge
on a live venue. The point of the entry is a runnable, validated,
risk-bounded document another developer can sweep: every threshold
above is a named parameter in `strategy.json`.

AI tools were used to draft this strategy and README; every number
above is from actually running the commands shown.
