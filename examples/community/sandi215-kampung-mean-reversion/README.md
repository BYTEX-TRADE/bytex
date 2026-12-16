# Kampung mean reversion

A long-only dip-buying strategy for ranging BTC/USDT markets, contributed by
[sandi215](https://github.com/sandi215) for the Bytex Open-Source Trading
Engine Hackathon (community strategy track).

## Idea

In a ranging market, a close stretched below the lower Bollinger band is
usually exhaustion, not the start of a trend — but only when momentum agrees
and the price is also cheap against the day's volume-weighted average. This
strategy requires all three before it buys, then sells into the snap-back at
the Bollinger middle. It stays out after a loss for 30 bars so a falling
market cannot make it catch the same knife twice.

## Rules

- **Market / input:** BTC/USDT spot, 1-minute bars (`SIM` venue in the
  backtest; retarget the instrument in `strategy.json` for a live venue).
- **Entry (all must hold, evaluated at bar close, only when flat):**
  - close < lower Bollinger band (period 20, k = 2.2);
  - RSI(14) < 28 (oversold);
  - close < daily VWAP;
  - cooldown gate open (30 bars after a losing close).
- **Exit:**
  - target: Bollinger middle band (level target, re-priced as the band moves);
  - stop: entry − 2 × ATR(14);
  - time stop: 240 bars (4 hours).
- **Sizing / risk:** risk-percent sizing at 0.1% of balance per trade,
  measured against the lower-band stop input; one position at a time
  (`onlyWhenFlat`).

Parameters (`bbPeriod`, `bbK`, `rsiMax`, `atrMult`, `riskPct`) are declared
in `strategy.json` and can be swept or overridden from the backtest config.

## Reproduce

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
Data: the repository's documented synthetic sample catalog, 20,160 one-minute
bars (2025-01-01 → 2025-01-15 UTC). Generate it exactly as the CLI guide
describes:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20160
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/sandi215-kampung-mean-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sandi215-kampung-mean-reversion/backtest.json \
  --output ./reports
```

`backtest.json` starts the SIM cash account at 100,000 USDT with no parameter
overrides; fees and fills are the simulated venue defaults for the sample
instrument (taker fills at bar prices).

## Reported result (`result.json`)

From the run above (currency: USDT):

| Figure | Value |
|---|---:|
| Positions (closed / open) | 15 (15 / 0) |
| Win rate | 80.0% (12 winners, 3 losers) |
| Start → end balance | 100,000.00 → 100,483.76 USDT |
| Net P&L | +483.76 USDT (+0.48%) |
| Fees paid | 3,000.72 USDT |
| Max drawdown | 878.00 USDT (0.87%) |
| Profit factor | 1.61 |
| Sharpe / Sortino | 2.61 / 4.13 |

Rerunning the commands above reproduces these figures exactly (the engine is
deterministic). Note the fee load: at 1-minute bars with risk-percent sizing
the position is large relative to the move, so fees dominate gross P&L — the
strategy is a ranging-market template, not investment advice, and the sample
data is synthetic.
