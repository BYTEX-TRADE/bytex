# Oversold rebound with trend filter

A mean-reversion dip buyer for one-minute BTCUSDT bars. It buys pullbacks that
are already turning up, but only inside an uptrend: the stochastic %K must
cross above %D while %D is still in the oversold zone, and the close must be
above its 50-bar simple moving average. The trend filter is the point of the
entry — an oversold reading in a downtrend is a falling knife, and this
strategy declines to catch it.

## Entry

All three conditions must hold on the same bar close:

1. **Turn:** stochastic %K(14) crosses above %D(3) (`cond.cross`, confirmed at
   the bar close).
2. **Oversold:** %D is still below 35, so the cross happens out of the
   oversold zone rather than mid-range noise.
3. **Trend:** the close is above the 50-bar SMA.

The order is a market buy of 0.25 BTC, placed only while flat. Entries are
evaluated in the `entry` phase; a fill moves the document to `manage`, and the
position closing moves it back.

## Exit and risk

- **Stop:** 1.5 × ATR(14) below the fill price.
- **Target:** 1.5R (1.5 times the entry-to-stop distance).
- **Trail:** after 1R of profit the stop moves to breakeven and never loosens.
- **Time stop:** 60 bars. A rebound entry is buying a turn that should
  complete quickly; a position that is still open an hour later is a
  different trade than the one that was entered, so it is closed.
- **Size:** fixed 0.25 BTC per trade, one position at a time.

Every number above is a document parameter (`stochK`, `stochD`,
`oversoldMax`, `trendPeriod`, `atrMult`, `targetR`, `timeStopBars`, `size`),
so a sweep can vary them without editing the graph.

## Reproduce the run

Data: the repository's seeded sample catalog — 5,000 one-minute SIM/BTCUSDT
bars from `TestData.RandomWalkBars` (the same generator the shipped
reference examples use), starting balances 1,000,000 USDT and 10 BTC, cash
account, default simulated-venue fees and fills.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/steady-auditor-93-oversold-rebound/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/steady-auditor-93-oversold-rebound/backtest.json --output ./reports
```

The backtest writes `reports/oversold-rebound-sample/result.json`; the copy
submitted with this entry is that file. Figures a reviewer can check in it
(all USDT unless noted):

- 183 orders, 59 positions (58 closed, 1 open at the end of the window)
- 27 winners, 31 losers — win rate 46.6%
- Ending balance 996,281.60 USDT from 1,000,000.00 USDT
  (total PnL −1,127.34, realized −1,122.46, commissions 1,569.79)
- Maximum drawdown 1,135.82 USDT (0.11%)

The sample series is a seeded random walk, which has no mean-reversion edge
to harvest, so the entry loses roughly its fees on it — reported as-is. The
submission is the reproducible setup and its risk controls, not a claim
that the parameters are profitable on synthetic data.

The run is deterministic: rerunning the same commands on the same commit
reproduces the same result file.
