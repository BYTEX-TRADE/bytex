# RSI snap-back with trend filter

## Idea
Buy short-term oversold dips only inside a longer uptrend: when 1-minute
RSI(14) falls below 28 while price is still above EMA(200), enter long.
The trend filter is there to avoid catching knives in a downtrend; the RSI
condition waits for a stretched short-term move inside that trend. A wide
ATR stop keeps the 1.5R target far enough away that round-trip commissions
do not dominate the trade.

## Market and inputs
- Instrument: `SIM/BTCUSDT`, 1-minute last-price candles.
- Indicators: RSI(14), EMA(200), ATR(14).
- Dataset: engine synthetic sample catalog, seed 7, 20,000 bars
  (2025-01-01T00:01Z to 2025-01-14T21:20Z in the generated catalog).
  This is synthetic random-walk data, not real market data; the result
  below demonstrates the strategy runs end to end and is **not** a
  profitability claim.

## Entry / exit
- Entry (flat only): RSI(14) < 28 AND close > EMA(200), market buy.
- Sizing: 10% of free quote balance per trade, one position at a time.
- Stop: entry − 2.5 × ATR(14). Target: +1.5R.
- Trail: stop moves to breakeven after +1R.
- Time stop: close after 90 bars.

## Reproduce (engine)
Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
From the repository root, with this strategy placed at
`examples/community/Ll521121521-sudo-rsi-snapback-trend-filter/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Ll521121521-sudo-rsi-snapback-trend-filter/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Ll521121521-sudo-rsi-snapback-trend-filter/backtest.json --output ./reports
```

The engine writes `reports/rsi-snapback-trend-filter/result.json`;
the submitted `result.json` is that file from the run below.
Starting balance 100,000 USDT, SIM cash venue, engine default
commission/fill assumptions.

## Result (engine, synthetic catalog seed 7, 20,000 bars)
- Positions: 11 closed, 0 open; 7 winners / 4 losers, win rate 63.6%.
- Final account value: 100,005.37 USDT (start 100,000 USDT).
- Total PnL: +5.37 USDT (+0.01%); commissions paid 220.32 USDT.
- Maximum drawdown: 91.68 USDT (0.09%). Profit factor 1.02.

Parameter note: defaults were chosen after a small documented sweep on
the same synthetic catalog (RSI entry 25/28/30/32/35 × ATR multiple
1.0–3.0, plus EMA 100/150/200/300 checks, at 5,000 and 20,000 bars).
Tighter stops (1.0–1.5 ATR) and looser entries (RSI 32–35) consistently
lost more to commission drag; RSI 28 with a 2.5 ATR stop was the most
robust combination across both sample sizes. On synthetic data this is
a fee-drag/robustness observation, not evidence of a market edge.

## Known issue
At submission time, upstream issue #2114 reports that including
`result.json` in a community directory can fail
`ShippedExampleTests`, conflicting with this directory's requirement to
include it. If CI fails for that reason, the figures above are the
engine output and `result.json` is attached for reviewer checking.

## AI disclosure
Strategy, configuration, and this README were drafted with AI
assistance. The submitter personally ran the validation and backtest
commands above and confirmed the results before submission, per
hackathon rules.
