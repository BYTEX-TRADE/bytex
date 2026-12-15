# Squeeze breakout with trend and money-flow confirmation

A long-only community strategy document for the Bytex engine. It trades one
idea: volatility compresses before it expands, so wait for the compression,
then only join the expansion when trend strength and money flow agree.

## The idea

Most breakout entries fail because they buy every poke above a band, including
the ones that happen in wide, noisy, already-extended conditions. This
strategy instead requires four things to line up on the same bar close:

1. **A squeeze, held.** Bollinger Band width (20 bars, 2σ) sits at a z-score
   below −0.5 against its own 50-bar history, and has done so for at least
   5 consecutive bars. The market has been unusually quiet, not just quiet
   for one bar.
2. **The release.** Price closes through the upper Bollinger Band.
3. **A trend is forming.** ADX(14) is above 20, so the move has directional
   strength behind it rather than being a one-bar spike in a range.
4. **Money is flowing in, but not exhausted.** MFI(14) is between 50 and 80:
   volume-weighted pressure is positive, yet the move is not already in
   blow-off territory.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, long only)
- Input: 1-minute bars, last price, provider source
- The same document can be pointed at a live venue instrument by changing the
  declared market key; nothing in the graph is simulation-specific.

## Entry, exit, sizing, risk

- **Entry:** market buy on the bar close where all four conditions hold,
  only when flat.
- **Sizing:** risk-percent sizing, 0.5% of account equity per trade, measured
  against the Bollinger middle band as the reference stop level for sizing.
- **Stop:** 1.5 × ATR(14) below entry.
- **Target:** 2.5R. After +1R the stop trails to breakeven, so a trade that
  has proven itself cannot turn into a full loss.
- **Time stop:** 240 bars. A squeeze release that has not worked within four
  hours of 1-minute bars is treated as stale and closed.
- **Cooldown:** after a losing close, entries are blocked for 30 bars. This
  stops the strategy from immediately re-buying the same failed squeeze.

All thresholds are document parameters (`bbPeriod`, `squeezeZ`,
`squeezeBars`, `adxMin`, `mfiMin`, `mfiMax`, `atrMult`, `riskPct`), so a
reviewer can sweep them without editing the graph.

## Reproduce the run

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (main at submission).

The reported figures come from the engine's own seeded synthetic data, so
anyone can regenerate the exact input — no data files to download and no
subscription needed. The generator is `TestData.RandomWalkBars` in
`examples/Bytex.Examples/TestData.cs`: a random walk starting at 50,000 USDT,
seed 7, 20,000 one-minute bars from 2025-01-01T00:00:00Z. This is synthetic
data; the numbers below prove the document runs end to end and behaves as
described, they are **not** evidence of live profitability.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/k10mei1997-squeeze-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/k10mei1997-squeeze-breakout/backtest.json --output ./reports
```

`backtest.json` starts the simulated cash account with 1,000,000 USDT and
10 BTC, uses the instrument's configured maker/taker fees (0.1% each) and
OHLC-path bar execution. The engine writes `reports/k10mei1997-squeeze-breakout/result.json`;
the submitted `result.json` in this directory is that file.

## Reported figures (check these in `result.json`)

| Figure | Value |
| --- | --- |
| Bars processed | 20,000 |
| Orders | 348 |
| Positions (closed / open) | 48 (48 / 0) |
| Winners / losers | 41 / 7 (win rate 85.4%) |
| Ending balance (USDT) | 1,112,465.57 |
| Realized PnL (USDT) | +112,465.57 (+11.25%) |
| Total commissions (USDT) | 100,904.14 |
| Max drawdown (USDT) | 22,965.16 (2.10%) |
| Profit factor | 5.85 |

One honest observation from the run: commissions are almost as large as the
net PnL. Risk-percent sizing against the middle band produces large
quantities when the band is close to price, so fee drag is the dominant cost
of this configuration on 1-minute bars. On a real venue the first change to
test would be a longer timeframe or a wider sizing reference; the parameter
surface is there for exactly that sweep.

## AI disclosure

This submission was prepared with AI assistance. Every command above was run
and verified by the submitter before submitting: the document validates with
0 warnings and the backtest reproduces the figures in the table.
