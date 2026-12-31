# Calm reversion

Volatility-gated mean reversion with a trend veto, as an Engine v2 strategy
document (`strategy.json`). Long only, one position at a time, no averaging
down.

## Idea

A dip is only worth fading when the market is calm and not actually trending
down. Three conditions must all hold on a 1-minute bar close before buying:

1. **Stretched** — the close sits at or below a **−2 z-score** against its
   rolling 240-bar mean (`ind.zscore`, period 240). The deviation has to be
   statistical, not just "price went down a bit".
2. **Calm volatility** — 20-bar Bollinger width ((upper − lower) / middle,
   k = 2) is **under 0.02** (2% of price). In a volatility spike the same
   z-score means something else, so the strategy stands aside.
3. **Flat slow trend** — the slope of the 120-bar EMA over 30 bars stays
   within **±0.02 %/bar**. This is the veto: no fading a market that is
   genuinely trending, in either direction.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated BTC/USDT spot).
- Input: 1-minute last-price bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`),
  evaluated on bar close.

## Entry and exit

- **Entry:** market buy when all three conditions above hold, only while flat
  (`onlyWhenFlat`), after a 30-bar cooldown following a losing close
  (`risk.cooldown`).
- **Stop:** 3 × ATR(14) below the entry reference close, computed in the
  document (`ind.math`: close − 3·ATR) and handed to both the order's
  risk-percent sizing and `risk.exit` as the stop level.
- **Target:** 1.5R (1.5× the entry-to-stop distance).
- **Trail:** stop moves to breakeven after +1R.
- **Time stop:** position closes after 240 bars (4 hours) if neither stop nor
  target was reached — a mean-reversion trade that has not reverted by then
  is treated as wrong, not held.

## Position sizing and risk

- `riskPercent` sizing: a stop-out costs **0.5% of the free USDT balance**,
  with a hard ceiling of **10% of balance** estimated notional
  (`maxPercentOfBalance`), so a very tight ATR cannot inflate the position.
- One position maximum (flat-only entry plus the entry/manage phase split:
  entry conditions are inactive while a position is open).
- No leverage, no shorting, no averaging down, no re-entry for 30 bars after
  a losing close.

Parameters (`zPeriod`, `entryZ`, `maxBandWidth`, `maxSlopePct`, `stopAtr`,
`riskPct`) are declared in the document and can be overridden in the
backtest configuration. Note: the lower slope bound (−0.02 %/bar) is a
constant in the document because a parameter reference cannot be negated;
`maxSlopePct` controls the upper bound.

## Backtest

Data is the repository's deterministic synthetic catalog — generated locally,
no subscription, nothing to redistribute:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/reinfold-calm-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/reinfold-calm-reversion/backtest.json --output ./reports
```

- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- Data: 20,000 synthetic 1-minute bars from `TestData.RandomWalkBars`
  (seed 7, start price 50,000, from 2025-01-01T00:01Z to
  2025-01-14T21:20Z), written by `write-sample-catalog ./catalog 20000`.
- Starting balance: 100,000 USDT, 0 BTC. Fees/fills: engine defaults for
  the SIM instrument (maker 0.02%, taker 0.05%).
- Validation: `valid (0 warnings)` with the catalog supplied.

Result (`result.json`, figures in USDT unless stated):

| Figure | Value |
| --- | ---: |
| Orders | 83 |
| Fills | 56 |
| Positions | 27 (27 closed, 0 open) |
| Win rate | 55.6% (15 winners, 12 losers) |
| Final account value | 100,155.86 USDT |
| Net P&L | +155.86 USDT (+0.16%) |
| Commissions | 540.99 USDT |
| Max drawdown | 289.92 USDT (0.29%) |
| Profit factor | 1.25 |
| Expectancy | +5.77 USDT/position |
| Avg position duration | 1h 28m 51s |

Honest caveats: this is one synthetic random-walk series with a built-in
upward drift, not market data, and commissions (540.99 USDT) are more than
3× the net profit — the strategy's edge on this data is thin and mostly
spent on fees. Shorter z-score periods traded far more often and lost money
to fees in local tests; the 240-bar period is what keeps trade count (27 in
~14 days) low enough for the reversion to cover costs. Treat the result as
"the document runs, validates, and behaves as described", not as evidence
of a live edge.

AI disclosure: this strategy document and README were authored with AI
assistance and then validated and backtested by running the engine; the
figures above are the engine's own output from the commands shown.
