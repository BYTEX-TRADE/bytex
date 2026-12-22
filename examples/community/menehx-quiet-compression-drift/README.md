# Quiet compression drift

Long only, and only while the market is quiet. Most breakout documents buy
expansion: price has already moved, volatility is rising, and the entry pays
for both. This one does the opposite timing. It waits for a *compressed*
volatility regime with a persistent upward drift, then buys the end of a
pullback inside that compression - a reclaim of the regression line - rather
than a break of a range.

## The idea

Three conditions define the regime, and the regime has to persist:

- **Quiet**: the z-score of ATR(14) over 100 bars is below −0.5
  (`ind.zscore` fed by `ind.atr`). Volatility is low relative to its own
  recent history, not low in absolute terms, so the rule travels across
  instruments and price levels.
- **Drifting up**: the slope of a 60-bar linear regression (`ind.linreg`) is
  positive.
- **Drifting cleanly**: the regression's R² is above 0.3, so the drift is a
  line price is actually following rather than noise a line was fitted to.

`cond.holdFor` requires all three for 8 consecutive bars. A one-bar dip in
ATR is not a regime; eight bars of it is the beginning of one.

**Entry** is `cond.cross`: the close crossing back above the regression line
while the held regime is in force. Inside a quiet up-drift, price spends time
below its own trend line on pullbacks; the reclaim is the pullback ending.
Nothing here chases a new high.

**Risk** is where most of the document lives:

- Stop 2.5 ATR below the regression line at entry (`ind.math` builds the
  level; the same level feeds `riskPercent` sizing, so size and stop agree).
- Risk 0.5% of balance per trade, with a hard ceiling of 20% of balance in
  notional - the ceiling is what binds when ATR is compressed, which is
  exactly when a risk-percent rule would otherwise buy the most.
- Target 2R, stop trailed to breakeven after 1R, 240-bar time stop
  (`risk.exit`). A quiet-regime trade that has not worked in four hours of
  1-minute bars is a thesis that expired, not a position to nurse.
- `risk.cooldown`: no re-entry for 120 bars after a losing close. The
  regime gate can stay true while price keeps failing; the cooldown is what
  stops the document paying for the same failed reclaim repeatedly.
- `risk.dailyLoss`: entries halt for the UTC day after 1% of balance is
  realised away.
- Phases keep the entry graph inactive while a position is open; the
  document re-arms on `protect:closed`.

## Market and timeframe

Written against `bx-market:v2/SIM/BTCUSDT`, 1-minute bars
(`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`). Retargeting is the usual
one edit to `instruments`/`candleSeriesDefinitions`; the parameters
(`volZ`, `fitMin`, `holdBars`, `stopAtr`, `riskPct`) are document parameters,
not constants buried in nodes.

## Reproduce the run

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. Data is the
shipped synthetic catalog: the seeded random walk (seed 7, start price
50,000) every example in this repository uses, 5,000 one-minute bars, so
there is no data file to share and no subscription to need. From the
repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/menehx-quiet-compression-drift/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/menehx-quiet-compression-drift/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account at 1,000,000 USDT + 10 BTC. The
instrument charges 0.1% maker and taker fees; fills are bounded by the
simulated book, which is why 18 orders produced 83 fills. `result.json` in
this directory is the engine's own output from that run, unedited.

## What the run says, and what it does not

On the seed-7 sample: 6 positions, all closed, all winners; USDT
1,000,000.00 → 1,005,668.02 (+5,668.02, +0.57%), fees 2,413.05 USDT,
maximum drawdown 1,645.68 USDT (0.16%), average hold about 3 hours.

Read that with the generator in mind: the sample random walk has a built-in
upward drift (`random - 0.48`), and over these 5,000 bars price rose from
50,000 to about 57,500. A long-only document *should* make money there; the
number above is not evidence of an edge, and this README does not claim one.

What I checked instead, with the same generator at other seeds and drift
settings (5,000 bars each, same configuration, only the catalog changed):

| Generator | Seeds | USDT PnL range | Positions per run |
|---|---|---|---|
| As shipped (drift up) | 1–12 | +1,580 to +8,509, all 12 positive | 4–12 |
| Driftless (`random - 0.50`) | 1–6 | −4,563 to +4,372, three up, three down | 3–7 |
| Drift down (`random - 0.52`) | 1–6 | −9,087 to −133, all 6 negative | 1–4 |

Three honest conclusions:

1. **The regime gate rations trades.** Even in a falling market it took only
   1–4 positions in 5,000 bars, because a persistent quiet up-drift is rare
   there. Turnover, and therefore fee drag at 0.1% a side, stays small:
   fees were 2,413 USDT on the submitted run against 5,668 of PnL, and the
   document is flat most of the time.
2. **It does not beat a driftless market.** Three up, three down is what a
   coin flip with a risk manager looks like. The value claimed here is the
   discipline - bounded loss per trade, a daily halt, no revenge re-entry -
   not alpha.
3. **It loses when the drift is down, slowly.** Worst down-drift run lost
   9,087 USDT (0.91% of the starting USDT) with a 10,415 USDT maximum
   drawdown. Long-only into a falling market loses; the gates decide how
   much, and here they kept it near 1% over 3.5 days of bars.

Known weaknesses: the regression line is a lagging anchor, so in a V-shaped
reversal the reclaim fires late; R² > 0.3 on 1-minute bars is a weak filter
that mainly rejects obvious chop; and the 20% notional ceiling, not the
0.5% risk rule, set the size on every trade of the submitted run - on a
smaller account the ceiling should be revisited before the risk percent is.

## Authorship

Written with an AI agent, then validated and backtested locally as above;
the figures in this README are from those runs, including the losing ones.
