# Quiet Channel, Loud Close

Long-only BTCUSDT 1-minute community strategy document for Bytex, by [@dreamberry-ibrahim](https://github.com/dreamberry-ibrahim).

## AI disclosure

AI assistance was used to design and author this strategy, its backtest configuration, and this README. That assistance is also disclosed in the pull request and in the DoraHacks submission. No live trading, paper trading against a real account, deposit, or exchange API key was used; the only run reported here is a deterministic backtest on Bytex's synthetic sample catalog.

## Thesis

Most channel breakouts are noise: price pokes above a band while the underlying trend is flat, momentum is already exhausted, or volatility is contracting. This strategy only buys a "loud close" — a bar that closes through the upper edge of a quiet regression channel while three independent confirmations agree that the move is a genuine thrust:

1. **Trend quality, not just direction.** The same 36-bar window used for the channel must have a rising linear-regression slope **and** an R-squared of at least 0.30, so entries require a trend that actually explains the price path rather than a few outlier bars.
2. **Momentum thrust without exhaustion.** The 14-bar Chande Momentum Oscillator (CMO) must be at or above 12 (buyers are pressing) but below 68 (the move is not already climactic).
3. **Volatility expansion.** 14-bar ATR must be rising over the last 5 bars (percent slope above zero), so the breakout is expanding range rather than drifting through the band.

A post-close cooldown then blocks immediate re-entry after any exit, which is where breakout systems most often churn themselves to death in chop.

## Entry rules

All of the following must be true on a bar close, with no position open:

- Close crosses above the upper edge of the 36-bar channel (`level.channel`, k = 1.6).
- 36-bar linear regression slope is above 0 and R-squared is at least 0.30.
- 14-bar CMO is at least 12 and below 68.
- 5-bar percent slope of 14-bar ATR is above 0.
- At least 18 bars have passed since the last position closed (`risk.cooldown`).

Position size is risk-based: 0.75% of equity risked to the stop level (`riskPercent` sizing, only when flat).

## Exit rules

- **Stop:** channel midline minus 1.2 x ATR(14) at entry (`risk.exit`, level-anchored).
- **Target:** 2.4R.
- **Breakeven:** stop moves to breakeven after +1R.
- **Time stop:** position is closed after 240 bars (4 hours on 1-minute bars) if neither stop nor target is reached.

## Parameters

| Parameter | Default | Meaning |
| --- | ---: | --- |
| `channelLookback` | 36 | Channel and regression window (bars) |
| `channelK` | 1.6 | Channel width multiplier |
| `minRSquared` | 0.30 | Minimum regression fit quality |
| `cmoFloor` | 12 | CMO thrust floor |
| `cmoCap` | 68 | CMO exhaustion cap |
| `atrStopMult` | 1.2 | Stop offset below channel mid, in ATR |
| `riskPct` | 0.75 | Percent of equity risked per trade |
| `cooldownBars` | 18 | Bars to wait after any close |
| `timeStopBars` | 240 | Maximum holding period (bars) |

## Backtest (synthetic data only)

`result.json` is the unedited output of a real Bytex engine backtest run on the deterministic synthetic sample catalog (5,000 BTCUSDT 1-minute bars, SIM venue, 100,000 USDT starting balance). It validates that the document loads, validates against the catalog, trades, and produces a report. **Synthetic data is not market data: these numbers say nothing about live performance and must not be read as a performance claim.**

| Metric | Value |
| --- | ---: |
| Iterations (bars) | 5,000 |
| Orders | 57 |
| Positions | 17 (16 closed, 1 open at end) |
| Winners / losers | 13 / 3 (win rate 81.25% of closed) |
| Total PnL (USDT) | +2,140.22 |
| Return | +2.14% |
| Max drawdown | 2,044.81 USDT (2.04%) |
| Profit factor | 2.27 |
| Expectancy per closed position | 143.85 USDT |
| Sharpe ratio (as reported) | 4.74 |
| Sortino ratio (as reported) | 9.52 |
| Total commissions (USDT) | 3,301.17 |

The Sharpe/Sortino values are artifacts of a short, smooth synthetic series and are reported only because the engine emits them. Note also that commissions are large relative to PnL at this bar frequency, which is itself a useful warning about 1-minute breakout churn.

## Reproduce

From the repository root:

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/dreamberry-ibrahim-quiet-channel-loud-close/strategy.json

dotnet run --project examples/Bytex.Examples -- write-sample-catalog \
  examples/community/dreamberry-ibrahim-quiet-channel-loud-close/catalog 5000

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/dreamberry-ibrahim-quiet-channel-loud-close/strategy.json \
  --catalog examples/community/dreamberry-ibrahim-quiet-channel-loud-close/catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/dreamberry-ibrahim-quiet-channel-loud-close/backtest.json \
  --output ./reports

cp reports/quiet-channel-loud-close-synthetic-5000/result.json \
  examples/community/dreamberry-ibrahim-quiet-channel-loud-close/result.json
rm -rf examples/community/dreamberry-ibrahim-quiet-channel-loud-close/catalog reports
```

## Limitations and next steps

- Long-only, single instrument, single timeframe; no regime filter beyond regression fit quality.
- The R-squared gate can lag at genuine trend starts, and the CMO band is a blunt exhaustion proxy.
- Parameters are round, principled defaults, not fitted values; any tuning should be done out-of-sample on real historical data with fees and slippage, which this submission deliberately does not claim.
- A natural extension is a short-side mirror and a volatility-regime switch that widens the channel in high-ATR conditions.

## Files

- `strategy.json` — the strategy document (schema 2.0).
- `backtest.json` — synthetic-catalog backtest configuration.
- `result.json` — unedited engine output from the run described above.
- `README.md` — this file.
