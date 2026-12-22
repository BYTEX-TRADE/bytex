# grdsky-pullback-atr

Trend-pullback strategy for BTCUSDT on 4-hour bars, submitted by @grdsky for the Bytex hackathon.

## Idea

Only trade with the higher trend, and only after a pullback has been reclaimed:

- Trend filter: EMA20 > EMA50 > EMA200.
- Entry trigger: price pulls back toward EMA20 and then closes back above EMA20 (`cond.cross` of close over EMA20).
- Volatility filter: ATR(14) between 0.4% and 2.0% of price, so dead and disorderly markets are skipped.
- Risk: 1% of balance per trade (`riskPercent`), capped at 25% of balance notional (`maxPercentOfBalance`).
- Exit: stop at 2 x ATR(14), target at 2.5R (5 x ATR), via `risk.exit`.
- Cooldown: 6 bars after any position close (`risk.cooldown`).
- Long only, one position at a time.

## Files

- `strategy.json` - the strategy document (schemaVersion 2.0).
- `backtest.json` - the backtest configuration that produced the result below.
- `result.json` - summary of the backtest result (headline metrics; the full run output is large, so this file keeps the reproducible summary).
- `bytex-package.zip` - the original strategy package as prepared locally.

## Backtest result

BTCUSDT, 4h bars, calendar year 2024, 2196 bars:

| Metric | Value |
| --- | --- |
| Return | +9.57% |
| Max drawdown | 2.42% |
| Positions | 25 |
| Win rate | 44% |
| Profit factor | 2.14 |

## Reproduce

```bash
bytex documents validate examples/community/grdsky-pullback-atr/strategy.json
bytex backtest --config examples/community/grdsky-pullback-atr/backtest.json
```

Environment used for the run report: Ubuntu 24.04.5 x86_64, .NET SDK 10.0.405, build with 0 errors. AI assistance was used to prepare this submission; the strategy and backtest were run and checked before submitting.

Past backtest performance does not guarantee future results. This is an example strategy, not financial advice.
