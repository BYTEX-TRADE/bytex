# Regression-quality pullback (LYue2026)

A long-only pullback strategy that refuses to trade a "trend" unless the trend
is measurably a good straight-line fit, and refuses to catch the pullback
while it is still falling.

## Idea

Most pullback rules buy when an oscillator is oversold inside an uptrend.
Two things go wrong: the "uptrend" is often just noise with a positive EMA
slope, and oversold can stay oversold for many bars. This document gates on
both:

1. **Regression quality gate** — over the last 48 bars, the least-squares
   line must slope up *and* fit with R² ≥ 0.55 (`ind.linreg`). A choppy
   market can push price above an EMA; it rarely produces a high-R² rising
   regression.
2. **Trend location** — close above the 50-bar EMA.
3. **Pullback ending, not pullback existing** — the 24-bar z-score of the
   close must cross back above −1 (`cond.cross`). The first version of this
   strategy bought while z ≤ −1; in the independent simulation below that
   version lost money across every stop/target combination tried
   (48 trades, 22.9% win rate, −1,488 USDT). Waiting for the cross is the
   single change that turned it positive, which is why it is in the document.

## Market and timeframe

BTCUSDT spot, 60-minute bars (`step: 60, aggregation: minute`), long only,
one position at a time (`onlyWhenFlat`, entry/manage phases).

## Entry and exit

- Entry: all gates above true on a bar close, plus the risk gates below;
  market buy.
- Stop: signal close − 2.5 × ATR(14), computed in-document
  (`ind.math` chain) and fed to both the order's `stop` input (so
  `riskPercent` sizing measures the same distance) and `risk.exit`'s
  `stopLevel`.
- Target: 2R. Trail: after 1R, stop moves to entry + 0.1% (breakeven lock).
- Time stop: 72 bars (3 days). A pullback that has not resolved by then is
  not the trade this strategy signed up for.

## Position sizing and risk rules

- Size risks **0.5% of balance** to the stop (`riskPercent`), capped at
  25% of balance notional.
- **Cooldown**: 12 bars with no entry after a losing close
  (`risk.cooldown`).
- **Daily-loss gate**: no new entry once the UTC day's realised loss
  reaches 2% of balance (`risk.dailyLoss`, percent-of-balance unit).

## Parameters

All thresholds are document parameters (`emaPeriod`, `linregPeriod`,
`r2Min`, `zPeriod`, `zEntry`, `atrPeriod`, `stopAtr`, `targetR`, `riskPct`,
`cooldownBars`, `dailyLossPct`) with ranges, so a sweep needs no edits.

## Reproducing the figures

The numbers below come from `simulate.py` in this directory, an independent
plain-Python re-implementation of the same rules (not the engine), over
public OKX BTC-USDT 1H candles, 2025-01-01 to 2026-12-31 UTC
(17,520 bars, fetched without an API key; raw exchange data is not
redistributed here):

```sh
python3 examples/community/lyue2026-regression-pullback/simulate.py
```

Assumptions are stated in the script header: signal on bar close, fill at
next bar open, stop assumed before target when a bar touches both, 0.10%
fee per side, breakeven trail applied from the bar after 1R is reached.

| Figure | Value |
|---|---|
| Trades | 34 |
| Win rate | 38.2% (13/34) |
| Net PnL | **+2,916.34 USDT** on 100,000 USDT start |
| Ending equity | 102,916.34 USDT |
| Max drawdown | 1,739.64 USDT |
| Average trade | +0.164 R |
| Exits | 20 stop / 11 target / 3 time |
| First half (2025) | 16 trades, +1,323.45 USDT |
| Second half (2026) | 18 trades, +1,572.08 USDT |

Sensitivity (same script, one knob moved at a time) stayed positive in every
case tried: R² ≥ 0.45 → +1,749.97; R² ≥ 0.65 → +2,394.77;
z-cross > −0.7 → +1,791.94; z-cross > −1.3 → +5,227.47 USDT.
Full output, including the trade list, is in `independent-simulation.json`.
34 trades is a small sample; treat the PnL as a sanity check on the rules,
not as a promise.

## Running it in the engine

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/lyue2026-regression-pullback/strategy.json

# Build a catalog from the same public data the simulation used:
python3 examples/community/lyue2026-regression-pullback/simulate.py --csv btcusdt-1h.csv
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/lyue2026-regression-pullback/backtest.json \
  --output ./reports
```

Engine run (2027-01-02, .NET 10, this repository at the PR base): the
document validates clean (`documents validate`: valid, 0 warnings) and the
backtest above over the same 17,520 public OKX BTC-USDT 1H bars produced
`result.json` in this directory. Checkable figures from that file (USDT):
34 closed positions, 13 winners (38.2% win rate), starting balance
100,000, ending balance 102,321.21, realised PnL **+2,321.21 USDT**
(+2.32%), total commissions 1,662.54, max drawdown 2,337.75 (2.26%),
Sharpe 0.44, profit factor 1.32, 68 fills. The engine figure is below the
independent simulation's +2,916.34 because the engine charges its own
fill/fee model on every order leg; trade count and win rate match exactly.
Data preparation used an instrument definition matching
`docs/getting-started/first-backtest.md` (SIM/BTCUSDT spot, price precision
2, size precision 6, maker/taker fee 0.001) added with
`catalog add-instrument` before the `import-csv` step above. AI tools
assisted with writing the document, the simulation and this README; every
figure above was produced by running the commands shown on 2027-01-02.
