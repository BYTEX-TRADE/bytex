# RSI reclaim trend resumption

A long-only trend-resumption strategy document (Engine version 2 JSON). It does
not buy breakouts and does not buy dips against the trend. It waits for a
pullback inside an established uptrend to end, and buys the moment short-term
momentum reclaims its slower baseline — before that baseline is overbought.

## Idea

1. **Trend filter** — close above EMA(500) on 1-minute bars. Below it, the
   strategy does nothing.
2. **Reclaim trigger** — RSI(21) crosses back above RSI(55) on a bar close.
   The fast oscillator recovering through the slow one is the evidence that
   the pullback is over; the strategy does not try to catch the low.
3. **Not-overbought guard** — RSI(55) must still be below 55 at entry, so the
   reclaim is early resumption, not chasing an extended move.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the one `marketKey` to run
  it elsewhere).
- Input: 1-minute bars, last price, evaluated on bar close.
- Long only, one position at a time (`onlyWhenFlat`).

## Entry and exit

- **Entry**: market buy when all three conditions hold on the same bar close.
- **Stop**: 120-bar range low minus 0.5 × ATR(14) (`risk.exit`, level anchor).
- **Target**: 2.5R.
- **Trail**: stop moves to breakeven after +1R.
- **Time stop**: 1440 bars (24 hours of 1-minute bars).

## Position sizing and risk

`riskPercent` sizing at 0.25% of balance per trade, capped at 10% of the free
quote balance (`maxPercentOfBalance`), so a tight stop can never stake more
than a tenth of the account.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `trendPeriod` | 500 | Trend EMA period in bars |
| `fastRsi` | 21 | Fast RSI period |
| `slowRsi` | 55 | Slow RSI period |
| `slowRsiCap` | 55 | Slow RSI must be below this at entry |
| `rangeLookback` | 120 | Bars for the stop range low |
| `riskPct` | 0.25 | Percent of balance risked per trade |

## Reproduce the run

From the repository root, with this directory copied to
`examples/community/mangobluego-sketch-rsi-reclaim/` and `documentPath` in
`backtest.json` updated to match:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/mangobluego-sketch-rsi-reclaim/strategy.json

dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/mangobluego-sketch-rsi-reclaim/backtest.json \
  --output ./reports
```

Data: the deterministic sample catalog (generated, seed 7, start price
50,000 USDT, from 2025-01-01T00:00:00Z), 20,000 one-minute bars, fees from
the sample instrument (maker/taker 0.001), starting balances 1,000,000 USDT
and 10 BTC, cash account on the SIM venue. The Engine writes
`reports/<run-id>/result.json`; copy that file into this directory before
opening the pull request.

## Independent check (not the Engine result)

The same rules were re-implemented in Python and run over a locally generated
20,000-bar random walk (seed 7, start 50,000, 0.1% taker fee both sides,
1,000,000 USDT start) as a sanity check that the logic trades and respects
its stop/target/time-stop rules: 36 positions, win rate 22.2%, PnL
+474.53 USDT, fees 7,175.67 USDT, maximum drawdown 17,990.91 USDT. This is
synthetic data with slight upward drift; it says nothing about live markets,
and it is not a substitute for the Engine's own `result.json`.

## AI disclosure

This strategy document and README were drafted with AI assistance, checked
against the shipped example documents (`breakout-retest`, `support-bounce`)
and the node catalog documentation. The submitter ran the Engine validation
(valid, 0 warnings) and the backtest above; the included `result.json` is the
Engine's own output from that run.
