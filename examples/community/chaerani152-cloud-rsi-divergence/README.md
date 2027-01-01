# RSI divergence with EMA trend filter

A long-only JSON strategy document for the Bytex engine (v2 document format).
It buys a bullish RSI divergence — price makes a lower low while RSI makes a
higher low — but only while the short-term trend is still up. No shipped
example uses a divergence trigger: `ema-cross` trades the EMA cross itself,
`breakout-retest` trades a range breakout, and `support-bounce` trades a
mean-reversion bounce. This is a different entry idea, not a parameter change
of any of them.

## Idea

Divergences mark exhaustion of a down-move. The filter keeps the trade with
the trend instead of against it: the fast EMA(12) must sit above the slow
EMA(48). A 12-bar cooldown after a losing trade stops the strategy from
re-entering the same fading move bar after bar.

## Market and data

- Instrument: BTCUSDT, spot, SIM venue in backtest.
- Input: 1-minute candles, close evaluated at the bar close.
- Backtest data: the engine's synthetic catalog — 5,000 one-minute bars of
  the seeded random walk the repository's own tests use (seed 7, start price
  50,000 USDT, from 2025-01-01T00:00:00Z). Generated with:
  `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000`
- Starting balances: 1,000,000 USDT and 10 BTC (same as the shipped document
  backtest). Fees are the instrument's own SIM fees (0.1% maker/taker).

## Entry (all three must hold on the bar close)

1. **Bullish RSI divergence** (`cond.pattern.divergence`, lookback 20):
   the close makes a lower low over the lookback while RSI(14) makes a
   higher low.
2. **Trend filter**: EMA(12) above EMA(48) (`cond.compare`, gt).
3. **Cooldown clear**: no losing close in the last 12 bars
   (`risk.cooldown`).

The buy is a market order, only when flat.

## Exit and risk

- **Stop**: under the low of the last 20 bars (excluding the current bar),
  minus 1.5 × ATR(14). Set by `risk.exit` when the position opens.
- **Target**: 2R (twice the entry-to-stop distance).
- **Trail**: once the trade is 1R in profit, the stop moves to breakeven and
  never loosens.
- **Time stop**: the position closes after 240 bars if neither the stop nor
  the target has fired.
- **Sizing**: risk 1% of the balance per trade (`riskPercent`), capped at 25%
  of the free balance (`maxPercentOfBalance`). The cap is what keeps a near
  stop from staking the whole account.

## Parameters

| Name | Default | Meaning |
| --- | --- | --- |
| fastEma | 12 | Fast EMA period |
| slowEma | 48 | Slow EMA period |
| rsiPeriod | 14 | RSI period |
| divLookback | 20 | Divergence lookback (bars) |
| rangeLookback | 20 | Range low lookback (bars) |
| atrMult | 1.5 | Stop distance in ATR multiples |
| riskPct | 1 | Percent of balance risked per trade |
| cooldownBars | 12 | Cooldown after a loss (bars) |
| timeStopBars | 240 | Time stop (bars, 0 disables) |

## Reproduce the run

From the repository root, with the sample catalog prepared:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/chaerani152-cloud-rsi-divergence/strategy.json --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest --config examples/community/chaerani152-cloud-rsi-divergence/backtest.json --output ./reports
```

The engine writes `reports/chaerani152-cloud-rsi-divergence/result.json`.
The run is deterministic: running it twice must produce the same figures.

## Backtest result

Measured from the real run in this workspace on 25 Dec 2026
(`reports/chaerani152-cloud-rsi-divergence/result.json`, deterministic —
re-run produces the same figures). Period 2025-01-01T00:01:00Z →
2025-01-04T11:20:00Z, 5,000 one-minute bars, starting balance 1,000,000 USDT
+ 10 BTC. Note this is the engine's synthetic random-walk catalog (seed 7),
not real market data, so the result shows the strategy runs and behaves
sensibly — it is not a claim about live-market profit.

| Figure | Value (from result.json) |
| --- | --- |
| Fills | 147 |
| Orders | 45 |
| Positions (closed) | 9 (closed 9, open 0) |
| Win rate | 66.7% (6 winners, 3 losers) |
| Average trade duration | 2h 27m |
| Final account value (USDT) | 1,002,300.81 |
| Realised PnL (USDT) | +2,300.81 (+0.23%) |
| Commissions (USDT) | 4,509.00 |
| Maximum drawdown (USDT) | 3,440.40 (0.34%) |
| Sharpe / Sortino | 3.66 / 6.51 |
| Profit factor | 2.02 |
| Expectancy per trade (USDT) | 255.65 |

## Notes for the reviewer

- The divergence node (`cond.pattern.divergence`) and the cooldown node
  (`risk.cooldown`) sit outside the entry/management phases on purpose: the
  divergence history and the cooldown timer must stay fresh while a position
  is open, otherwise they would resume on stale data when the entry phase is
  entered again. The entry gate itself (`cond.all`) lives in the entry phase,
  as in the shipped examples.
- Long only: the SIM backtest venue is a cash spot account, so no short side
  is attempted.
