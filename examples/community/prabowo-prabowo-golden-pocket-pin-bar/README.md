# Golden-pocket pin bar with SAR gate

A long-only retracement strategy as a version 2 strategy document
(`strategy.json`). It buys only when three independent conditions coincide:

1. **Location** — the close has retraced into the deep half of the last
   confirmed swing leg: between the 50% and 78.6% Fibonacci levels measured
   from the last swing high down to the last swing low (`level.swing` with
   strength 5, `level.fib` direction `up`). This is the zone traders call the
   "golden pocket" (around the 61.8% level), widened to a band because a
   single line is not a level price respects to the tick.
2. **Rejection** — the bar is a bullish pin bar (`cond.pattern.pinBar`,
   wick at least 0.66 of the range, body at most 0.3): sellers pushed price
   down into the zone and buyers pushed it back within the same bar.
3. **Trend state** — the parabolic SAR (`ind.psar`, step 0.02, maximum 0.2)
   is still below price (`direction > 0`), so the retracement is happening
   inside an uptrend the SAR has not yet given up on.

Any one of these on its own is weak: a Fibonacci level is a line price can
fall straight through, pin bars fire in the middle of nowhere, and the SAR
lags. The entry is the coincidence.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated BTC/USDT spot).
- Input: 1-minute last-price bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), evaluated on bar close.
- The document is instrument-agnostic apart from the market key; retargeting
  is the one `marketKey` edit described in the strategy document guide.

## Entry and exit

- **Entry:** market buy when all three conditions above are true on a bar
  close, only while flat, and only while the risk gates below allow it.
- **Stop:** below the swing low that defines the retracement, minus a buffer
  of 0.5 × ATR(14) (`risk.exit`, level-anchored). If the swing low goes, the
  retracement thesis is wrong, not merely early.
- **Target:** 2R (twice the entry-to-stop distance).
- **Trail:** stop moves to breakeven after +1R; it never loosens.
- **Time stop:** position is closed after 240 bars (4 hours on 1-minute
  bars) if neither stop nor target has been reached.

## Position sizing and risk rules

- Risk-based sizing: `riskPercent` 0.5% of the balance risked to the stop,
  with a hard ceiling of `maxPercentOfBalance` 20% so a very tight stop
  cannot turn "risk half a percent" into holding a fifth of the account
  many times over.
- One position at a time (`onlyWhenFlat`, entry phase until the position
  closes).
- Cooldown: no new entry for 30 bars after a losing trade
  (`risk.cooldown`), so a failed zone is not immediately re-bought bar
  after bar.
- Daily loss limit: no new entries once the day's realised loss reaches 2%
  of the free balance (`risk.dailyLoss`, UTC day).

Parameters (`swingStrength`, `pinWickRatio`, `pinBodyMax`, `sarStep`,
`sarMax`, `riskPct`, `stopBufferAtr`, `dailyLossPct`) are declared in the
document with ranges, so a sweep can vary them without editing the graph.
The shipped values are the textbook defaults for the pin bar and SAR, not
values tuned on the backtest below.

## Backtest

Configuration: `backtest.json` in this directory. Starting balances
1,000,000 USDT and 10 BTC on the SIM cash venue; the instrument's shipped
fee model applies (0.1% maker/taker in the sample instrument). No parameter
overrides: the document runs exactly as submitted.

Data: the repository's seeded synthetic sample catalog — 5,000 one-minute
bars of the deterministic random walk `write-sample-catalog` generates
(seed 7, start price 50,000, from 2025-01-01T00:01Z to
2025-01-04T11:20Z). This is generated data, not market data: the run proves
the document executes, sizes, protects and exits as described and is
reproducible; it is not evidence of an edge on a real venue. The sample
walk drifts upward, which flatters any long-only strategy, and the figures
below should be read with that in mind.

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.

### Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/prabowo-prabowo-golden-pocket-pin-bar/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/prabowo-prabowo-golden-pocket-pin-bar/backtest.json --output ./reports
```

Validation reports `valid (0 warnings)`. The backtest writes
`reports/golden-pocket-pin-bar/result.json`; re-running it reproduces every
figure below exactly (verified: two runs identical apart from the run
timestamps).

### Reported figures (USDT unless stated)

| Figure | Value |
| --- | ---: |
| Bars / iterations | 5,000 |
| Orders | 56 |
| Positions (closed / open) | 14 (14 / 0) |
| Winners / losers | 11 / 3 (win rate 78.6%) |
| Starting balance | 1,000,000.00 |
| Ending balance | 1,001,102.27 |
| Total PnL (all realised) | +1,102.27 (+0.11%) |
| Commissions paid | 5,605.49 |
| Max drawdown | 4,180.27 (0.42%) |
| Profit factor | 1.26 |
| Sharpe / Sortino | 1.62 / 2.70 |
| Average winner / loser | +489.72 / −1,428.21 |
| Average holding time | 1 h 56 m |

The full engine JSON result is in `result.md` in this directory. It is
deliberately not named `result.json`: while #2114 is open,
`ShippedExampleTests` tries to load every `*.json` under `examples/` as an
input document, so a community `result.json` makes CI fail for reasons
unrelated to the strategy, and the community README requires CI to pass
before a strategy can be accepted. The JSON in `result.md` is the engine
output verbatim; renaming it to `result.json` once #2118 (or an equivalent
fix) merges is a one-line change I am happy to make on request.

## Notes from running it

- A first version used a bullish engulfing bar as the candle confirmation
  and produced zero trades on this catalog: the synthetic bars are gapless
  (each open equals the previous close), so a body can never strictly
  engulf the previous body. The pin-bar rejection is the confirmation that
  can actually occur on bar data of this shape, and it is also the more
  precise statement of the idea (rejection of the zone, not just a strong
  close).
- Fees dominate: 5,605.49 USDT of commissions against 1,102.27 USDT of net
  PnL on a 1,000,000 USDT account. On 1-minute bars with a 0.1% taker fee,
  this strategy trades too often for its average win; a slower timeframe
  or a wider target would be the first things to test on real data.
