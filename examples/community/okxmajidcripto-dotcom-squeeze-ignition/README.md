# Squeeze ignition with trend-quality gate

Long-only volatility-compression breakout for **SIM BTC/USDT, 1-minute bars**
(the seeded synthetic catalog described below; the document itself only names
`bx-market:v2/SIM/BTCUSDT`, so retargeting it is a one-line instrument edit).

## Idea

Most 1-minute breakouts are fee donations. This strategy only buys when four
independent conditions agree on the same bar close, so the breakout starts
from compression, in a market that is already trending, before momentum is
stretched:

1. **Ignition** — the close crosses above the upper Keltner channel
   (EMA 20 ± 1.5 × ATR 10).
2. **Compression** — Bollinger bandwidth (20, 2σ) is still below 0.008, i.e.
   the move is leaving a quiet regime rather than chasing an expanded one.
3. **Trend quality** — ADX(14) is above 25.
4. **Not stretched** — RSI(14) is below 68.

## Entry, exit, sizing and risk

- **Entry:** market buy on the bar close where all four conditions hold,
  only when flat.
- **Sizing:** `riskPercent` 0.5% of balance, measured against the distance
  to the lower Keltner channel (wired into the order's `stop` input, which
  the validator requires for risk-percent sizing), capped at 25% of balance
  in notional. Because that reference distance is wider than the protective
  stop, the realised risk per trade is smaller than 0.5%.
- **Protective exit (`risk.exit`):** stop 1.5 × ATR(14) below entry, target
  2.2R, stop trailed to breakeven after 1R, and a 90-bar time stop.
- **Portfolio guards:** at most one open position on the instrument, a
  30-bar cooldown after a losing close, and entries halted for the UTC day
  after 1% of balance in realised losses.

Parameters (`bbPeriod`, `maxWidth`, `keltnerPeriod`, `adxFloor`, `rsiCap`,
`riskPct`, `stopAtr`) are declared in `strategy.json` with ranges, so a
sweep can vary them without editing nodes.

## Data and reproduction

Engine commit: `3019939dab7045b6fc9102ba1a93f1e6407f760e` (Engine 1.0.3),
.NET SDK 10.0.405, Ubuntu 24.04.5 LTS.

The backtest uses the repository's own seeded synthetic catalog — no
download and no venue account. `write-sample-catalog` generates 20,000
one-minute SIM BTC/USDT bars from `TestData.RandomWalkBars` (seed 7, start
price 50,000 USDT, starting 2025-01-01T00:01:00Z), with the sample
instrument's 0.1% maker/taker fees. `backtest.json` starts the SIM cash
account at 100,000 USDT, uses the simulated venue's default fill model, and
applies no parameter overrides. From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/okxmajidcripto-dotcom-squeeze-ignition/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/okxmajidcripto-dotcom-squeeze-ignition/backtest.json --output ./reports
```

Validation output: `Squeeze ignition with trend-quality gate: valid (0 warnings)`.
The run was repeated and reproduced the same orders, positions and ending
balance exactly.

## Result (from `result.json`, USDT)

This strategy **lost money** on the seeded synthetic series; the figures are
reported as run, not tuned away.

| Figure | Value |
| --- | ---: |
| Period | 2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z (20,000 bars) |
| Orders | 45 |
| Positions | 15 closed, 0 open (2 winners, 13 losers, win rate 13.3%) |
| Fills | 35 |
| Starting balance | 100,000.00 USDT |
| Ending balance | 98,903.00254889 USDT |
| Realised PnL | −1,096.99745111 USDT (−1.10%) |
| Commissions | 745.81456277 USDT |
| Max drawdown | 1,096.99745111 USDT (1.10%) |
| Profit factor | 0.12 |

Commissions are about two-thirds of the loss: at 1-minute frequency with
0.1% taker fees, the four-condition gate still trades too often for the
edge it finds in a random walk. That is the honest takeaway — the risk
controls bounded the damage to about 1.1% over two simulated weeks, but
there is no evidence of a positive edge here, and this is synthetic data,
not a live-market result. Do not trade it with real funds on this evidence.

AI assistance was used to draft this strategy document and README; every
figure above comes from the backtest actually run as documented.
